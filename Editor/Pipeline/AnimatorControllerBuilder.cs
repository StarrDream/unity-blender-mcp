using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityBlenderMcp.Editor.Server;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Pipeline
{
    /// <summary>
    /// Automatically creates and wires Unity AnimatorController state machines from imported FBX
    /// AnimationClips, and supports custom declarative state-machine definitions via MCP.
    /// </summary>
    public static class AnimatorControllerBuilder
    {
        public static AnimatorController BuildAutoController(
            string controllerAssetPath,
            List<AnimationClip> clips,
            Dictionary<string, object> customSpec = null)
        {
            if (customSpec != null && customSpec.Count > 0)
                return BuildFromCustomSpec(controllerAssetPath, clips, customSpec);

            if (clips == null || clips.Count == 0)
                return null;

            MaterialPipelineBuilder.EnsureAssetFolderExists(Path.GetDirectoryName(controllerAssetPath)?.Replace('\\', '/'));

            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerAssetPath) != null)
                AssetDatabase.DeleteAsset(controllerAssetPath);

            var controller = AnimatorController.CreateAnimatorControllerAtPath(controllerAssetPath);
            var sm = controller.layers[0].stateMachine;

            var statesByName = new Dictionary<string, AnimatorState>(StringComparer.OrdinalIgnoreCase);
            AnimatorState idleState = null;
            AnimatorState walkState = null;
            AnimatorState runState = null;

            int col = 0;
            foreach (var clip in clips)
            {
                Vector3 pos = new Vector3(280f + (col % 3) * 240f, 40f + (col / 3) * 110f, 0f);
                var state = sm.AddState(clip.name, pos);
                state.motion = clip;
                statesByName[clip.name] = state;
                col++;

                string lower = clip.name.ToLowerInvariant();
                if (idleState == null && (lower.Contains("idle") || lower.Contains("stand") || lower.Contains("breathe")))
                    idleState = state;
                else if (walkState == null && lower.Contains("walk"))
                    walkState = state;
                else if (runState == null && (lower.Contains("run") || lower.Contains("sprint")))
                    runState = state;
            }

            if (idleState == null && clips.Count > 0)
                idleState = statesByName[clips[0].name];

            sm.defaultState = idleState;

            // Wire locomotion transitions (Idle <-> Walk <-> Run) using float Speed
            bool hasLocomotion = walkState != null || runState != null;
            if (hasLocomotion)
            {
                controller.AddParameter("Speed", AnimatorControllerParameterType.Float);

                if (walkState != null)
                {
                    AddTransition(idleState, walkState, false, 0.15f, ("Speed", AnimatorConditionMode.Greater, 0.1f));
                    AddTransition(walkState, idleState, false, 0.15f, ("Speed", AnimatorConditionMode.Less, 0.1f));
                }

                if (walkState != null && runState != null)
                {
                    AddTransition(walkState, runState, false, 0.15f, ("Speed", AnimatorConditionMode.Greater, 0.6f));
                    AddTransition(runState, walkState, false, 0.15f, ("Speed", AnimatorConditionMode.Less, 0.6f));
                }
                else if (runState != null && walkState == null)
                {
                    AddTransition(idleState, runState, false, 0.15f, ("Speed", AnimatorConditionMode.Greater, 0.1f));
                    AddTransition(runState, idleState, false, 0.15f, ("Speed", AnimatorConditionMode.Less, 0.1f));
                }
            }

            // Wire non-locomotion action clips (Attack, Jump, Hit, Die, etc.) via Trigger from AnyState
            foreach (var kv in statesByName)
            {
                var st = kv.Value;
                if (st == idleState || st == walkState || st == runState)
                    continue;

                string triggerName = MakeSafeIdentifier(st.name);
                if (!HasParameter(controller, triggerName))
                    controller.AddParameter(triggerName, AnimatorControllerParameterType.Trigger);

                var anyT = sm.AddAnyStateTransition(st);
                anyT.hasExitTime = false;
                anyT.duration = 0.1f;
                anyT.canTransitionToSelf = false;
                anyT.AddCondition(AnimatorConditionMode.If, 0f, triggerName);

                // Non-death clips automatically return to default state after finishing
                string lower = st.name.ToLowerInvariant();
                bool isTerminal = lower.Contains("die") || lower.Contains("death") || lower.Contains("dead");
                if (!isTerminal && idleState != null && idleState != st)
                {
                    var back = st.AddTransition(idleState);
                    back.hasExitTime = true;
                    back.exitTime = 0.9f;
                    back.duration = 0.15f;
                }
            }

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return controller;
        }

        public static AnimatorController BuildFromCustomSpec(
            string controllerAssetPath,
            List<AnimationClip> clips,
            Dictionary<string, object> spec)
        {
            MaterialPipelineBuilder.EnsureAssetFolderExists(Path.GetDirectoryName(controllerAssetPath)?.Replace('\\', '/'));

            if (AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerAssetPath) != null)
                AssetDatabase.DeleteAsset(controllerAssetPath);

            var controller = AnimatorController.CreateAnimatorControllerAtPath(controllerAssetPath);
            var sm = controller.layers[0].stateMachine;

            var clipLookup = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            if (clips != null)
            {
                foreach (var c in clips)
                    clipLookup[c.name] = c;
            }

            // Parameters: [{ "name": "Speed", "type": "Float", "default": 0 }]
            var paramList = MiniJson.GetList(spec, "parameters");
            if (paramList != null)
            {
                foreach (var pObj in paramList)
                {
                    if (!(pObj is Dictionary<string, object> pDict)) continue;
                    string pName = MiniJson.GetString(pDict, "name");
                    string pType = MiniJson.GetString(pDict, "type", "Trigger");
                    if (string.IsNullOrEmpty(pName) || HasParameter(controller, pName)) continue;

                    var param = new AnimatorControllerParameter
                    {
                        name = pName,
                        type = ParseParamType(pType),
                        defaultFloat = MiniJson.GetFloat(pDict, "default", 0f),
                        defaultInt = MiniJson.GetInt(pDict, "default", 0),
                        defaultBool = MiniJson.GetBool(pDict, "default", false)
                    };
                    controller.AddParameter(param);
                }
            }

            // States: [{ "name": "Idle", "clip": "Idle", "speed": 1.0, "is_default": true }]
            var statesByName = new Dictionary<string, AnimatorState>(StringComparer.OrdinalIgnoreCase);
            var stateList = MiniJson.GetList(spec, "states");
            string defaultStateName = MiniJson.GetString(spec, "default_state");

            if (stateList != null)
            {
                int idx = 0;
                foreach (var sObj in stateList)
                {
                    if (!(sObj is Dictionary<string, object> sDict)) continue;
                    string sName = MiniJson.GetString(sDict, "name");
                    if (string.IsNullOrEmpty(sName)) continue;

                    Vector3 pos = new Vector3(280f + (idx % 3) * 240f, 40f + (idx / 3) * 110f, 0f);
                    var state = sm.AddState(sName, pos);
                    state.speed = MiniJson.GetFloat(sDict, "speed", 1f);

                    string clipName = MiniJson.GetString(sDict, "clip", sName);
                    if (TryFindClip(clipLookup, clipName, out var clip))
                        state.motion = clip;

                    statesByName[sName] = state;
                    if (MiniJson.GetBool(sDict, "is_default", false) ||
                        (!string.IsNullOrEmpty(defaultStateName) && string.Equals(sName, defaultStateName, StringComparison.OrdinalIgnoreCase)))
                    {
                        sm.defaultState = state;
                    }
                    idx++;
                }
            }

            if (sm.defaultState == null && statesByName.Count > 0)
                sm.defaultState = statesByName.Values.First();

            // Transitions: [{ "from": "Idle" | "AnyState", "to": "Walk", "has_exit_time": false, "exit_time": 0.9, "duration": 0.15, "conditions": [{ "param": "Speed", "mode": "Greater", "threshold": 0.1 }] }]
            var transList = MiniJson.GetList(spec, "transitions");
            if (transList != null)
            {
                foreach (var tObj in transList)
                {
                    if (!(tObj is Dictionary<string, object> tDict)) continue;
                    string fromName = MiniJson.GetString(tDict, "from", "");
                    string toName = MiniJson.GetString(tDict, "to", "");
                    if (!statesByName.TryGetValue(toName, out var toState)) continue;

                    AnimatorStateTransition trans;
                    if (string.Equals(fromName, "AnyState", StringComparison.OrdinalIgnoreCase) || fromName == "*")
                    {
                        trans = sm.AddAnyStateTransition(toState);
                        trans.canTransitionToSelf = MiniJson.GetBool(tDict, "can_transition_to_self", false);
                    }
                    else if (statesByName.TryGetValue(fromName, out var fromState))
                    {
                        trans = fromState.AddTransition(toState);
                    }
                    else
                    {
                        continue;
                    }

                    trans.hasExitTime = MiniJson.GetBool(tDict, "has_exit_time", false);
                    trans.exitTime = MiniJson.GetFloat(tDict, "exit_time", 0.9f);
                    trans.duration = MiniJson.GetFloat(tDict, "duration", 0.15f);

                    var conds = MiniJson.GetList(tDict, "conditions");
                    if (conds != null)
                    {
                        foreach (var cObj in conds)
                        {
                            if (!(cObj is Dictionary<string, object> cDict)) continue;
                            string paramName = MiniJson.GetString(cDict, "param");
                            string modeStr = MiniJson.GetString(cDict, "mode", "If");
                            float threshold = MiniJson.GetFloat(cDict, "threshold", 0f);
                            if (string.IsNullOrEmpty(paramName)) continue;
                            trans.AddCondition(ParseConditionMode(modeStr), threshold, paramName);
                        }
                    }
                }
            }

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();
            return controller;
        }

        private static void AddTransition(
            AnimatorState from,
            AnimatorState to,
            bool hasExitTime,
            float duration,
            params (string param, AnimatorConditionMode mode, float threshold)[] conditions)
        {
            var t = from.AddTransition(to);
            t.hasExitTime = hasExitTime;
            t.duration = duration;
            foreach (var c in conditions)
                t.AddCondition(c.mode, c.threshold, c.param);
        }

        private static bool HasParameter(AnimatorController controller, string name)
        {
            return controller.parameters.Any(p => string.Equals(p.name, name, StringComparison.Ordinal));
        }

        private static bool TryFindClip(Dictionary<string, AnimationClip> lookup, string query, out AnimationClip clip)
        {
            if (lookup.TryGetValue(query, out clip)) return true;
            foreach (var kv in lookup)
            {
                if (kv.Key.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    clip = kv.Value;
                    return true;
                }
            }
            clip = null;
            return false;
        }

        private static AnimatorControllerParameterType ParseParamType(string typeStr)
        {
            switch ((typeStr ?? "").ToLowerInvariant())
            {
                case "float": return AnimatorControllerParameterType.Float;
                case "int":
                case "integer": return AnimatorControllerParameterType.Int;
                case "bool":
                case "boolean": return AnimatorControllerParameterType.Bool;
                default: return AnimatorControllerParameterType.Trigger;
            }
        }

        private static AnimatorConditionMode ParseConditionMode(string modeStr)
        {
            switch ((modeStr ?? "").ToLowerInvariant())
            {
                case "ifnot":
                case "false": return AnimatorConditionMode.IfNot;
                case "greater":
                case ">": return AnimatorConditionMode.Greater;
                case "less":
                case "<": return AnimatorConditionMode.Less;
                case "equals":
                case "==": return AnimatorConditionMode.Equals;
                case "notequal":
                case "!=": return AnimatorConditionMode.NotEqual;
                default: return AnimatorConditionMode.If;
            }
        }

        private static string MakeSafeIdentifier(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Play";
            var chars = raw.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray();
            string s = new string(chars);
            return string.IsNullOrEmpty(s) ? "Play" : s;
        }
    }
}
