using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityBlenderMcp.Editor.Config
{
    public enum UiLanguage
    {
        ZhCn = 0,
        EnUs = 1
    }

    /// <summary>
    /// Bilingual (Simplified Chinese / English) localization store for Unity Blender MCP Editor UI.
    /// Persisted via EditorPrefs and updates all open UI panels live on toggle.
    /// </summary>
    public static class Localization
    {
        private const string PrefKey = "UnityBlenderMcp_UiLanguage";
        private static UiLanguage? _current;

        public static event Action LanguageChanged;

        public static UiLanguage Current
        {
            get
            {
                if (!_current.HasValue)
                {
                    if (EditorPrefs.HasKey(PrefKey))
                    {
                        _current = (UiLanguage)EditorPrefs.GetInt(PrefKey, 0);
                    }
                    else
                    {
                        _current = Application.systemLanguage == SystemLanguage.Chinese ||
                                   Application.systemLanguage == SystemLanguage.ChineseSimplified ||
                                   Application.systemLanguage == SystemLanguage.ChineseTraditional
                            ? UiLanguage.ZhCn
                            : UiLanguage.EnUs;
                    }
                }
                return _current.Value;
            }
        }

        public static bool IsChinese => Current == UiLanguage.ZhCn;

        public static void SetLanguage(UiLanguage lang)
        {
            if (_current.HasValue && _current.Value == lang)
                return;
            _current = lang;
            EditorPrefs.SetInt(PrefKey, (int)lang);
            LanguageChanged?.Invoke();
        }

        public static string T(string key)
        {
            var table = IsChinese ? Zh : En;
            if (table.TryGetValue(key, out string val))
                return val;
            if (En.TryGetValue(key, out string fallback))
                return fallback;
            return key;
        }

        public static string Tf(string key, params object[] args)
        {
            try { return string.Format(T(key), args); }
            catch { return T(key); }
        }

        private static readonly Dictionary<string, string> Zh = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["window_title"] = "Unity Blender MCP",
            ["status_running"] = "运行中",
            ["status_stopped"] = "已停止",
            ["copy_url_tooltip"] = "复制 MCP 地址",
            ["copied_url"] = "已复制 MCP 地址",
            ["copied_http_cfg"] = "已复制 Streamable HTTP MCP 配置",
            ["copied_stdio_cfg"] = "已复制 Stdio 多工程桥接配置",
            ["copied_script_path"] = "已复制 mcp_server.py 路径",
            ["copied_logs"] = "已复制日志到剪贴板",
            ["wrote_mcp_json"] = "已写入 .mcp.json 到 Unity 工程根目录",
            ["settings_tooltip"] = "打开设置抽屉",
            ["toggle_server_tooltip"] = "启动或停止 Unity MCP 服务",

            ["tab_workspace"] = "工作台",
            ["tab_ai_config"] = "AI 接入",
            ["tab_tools"] = "MCP 工具",
            ["tab_logs"] = "调用日志",

            ["update_available"] = "发现新版本 v{0}（当前 v{1}）",
            ["update_now"] = "UPM 一键更新",
            ["update_view"] = "查看仓库",
            ["update_checking"] = "检查更新中...",
            ["update_up_to_date"] = "已是最新版本 (v{0})",
            ["update_failed"] = "检查更新失败：{0}",
            ["update_started"] = "已触发 Unity Package Manager 更新，请稍候...",
            ["check_update"] = "检查更新",

            ["card_unity_title"] = "Unity MCP 服务",
            ["card_unity_sub"] = "单入口统一 MCP，自动注册至多工程路由表",
            ["card_blender_title"] = "无头 Blender 后台引擎",
            ["card_blender_sub"] = "全程后台静默建模，无需手动打开 Blender",
            ["card_quick_title"] = "快捷操作",
            ["card_quick_sub"] = "常用调试与资产工作流一键直达",

            ["label_project"] = "当前工程",
            ["label_unity_ver"] = "Unity 版本",
            ["label_pipeline"] = "渲染管线",
            ["label_mcp_port"] = "MCP 端口",
            ["label_blender_state"] = "后台状态",
            ["label_blender_ver"] = "Blender 版本",
            ["label_blender_exe"] = "程序路径",
            ["label_blender_ready"] = "后台就绪",
            ["label_blender_standby"] = "待命（AI 调用时自动静默启动）",
            ["label_blender_missing"] = "未检测到本机 Blender，请在右侧设置中指定路径",

            ["btn_warmup_blender"] = "预热后台 Blender",
            ["btn_restart_blender"] = "重启后台引擎",
            ["btn_stop_blender"] = "停止后台",
            ["btn_open_gui"] = "Blender 界面预览",
            ["btn_browse"] = "浏览...",
            ["btn_reset_scene"] = "清空 Blender 场景",
            ["btn_render_preview"] = "渲染无头预览图",
            ["btn_open_output"] = "定位输出目录",
            ["btn_refresh_assets"] = "刷新资产库",
            ["btn_copy"] = "复制",
            ["btn_copy_config"] = "复制 JSON 配置",
            ["btn_write_mcp_json"] = "写入工程 .mcp.json",
            ["btn_copy_script"] = "复制桥接脚本路径",
            ["btn_clear"] = "清空",
            ["btn_copy_all"] = "复制全部",

            ["ai_http_title"] = "Streamable HTTP 直连（推荐）",
            ["ai_http_badge"] = "零依赖 · 单工程直连",
            ["ai_http_desc"] = "适用于 Antigravity、Cursor、Claude Code、Windsurf、VS Code 等支持 HTTP MCP 的客户端，无需外部 Python。",
            ["ai_stdio_title"] = "Python Stdio 多工程桥接",
            ["ai_stdio_badge"] = "多工程热切换",
            ["ai_stdio_desc"] = "适用于 Claude Desktop 或需要全局一个入口动态切换多个 Unity 工程的场景（支持直接说「连接某某工程的建模 MCP」）。",
            ["ai_prompt_title"] = "推荐提示词示例",
            ["ai_prompt_body"] = "「连接当前 Unity 工程的建模 MCP。帮我建一把带发光符文和待机/挥砍动画的科幻能量剑，直接导出 FBX 到 Unity 并自动配好材质、Prefab 和 Animator 动画状态机。」",
            ["ai_preview_title"] = "配置预览",
            ["ai_mode_http"] = "HTTP 直连配置",
            ["ai_mode_stdio"] = "Stdio 桥接配置",
            ["ai_mode_stdio_global"] = "全局多工程配置",

            ["tools_search_placeholder"] = "搜索工具名或功能描述...",
            ["tools_count_fmt"] = "共 {0} 个内置 MCP 工具",
            ["tools_params"] = "参数",
            ["tools_no_params"] = "无必填参数",

            ["logs_search_placeholder"] = "过滤日志内容...",
            ["logs_empty"] = "暂无 MCP 调用记录。AI 连接并调用工具后将实时显示在这里。",

            ["footer_calls"] = "调用",
            ["footer_ok"] = "成功",
            ["footer_blender_on"] = "Blender 后台运行",
            ["footer_blender_off"] = "Blender 待命",
            ["footer_github"] = "GitHub",

            ["drawer_title"] = "插件设置",
            ["drawer_sec_server"] = "MCP 服务与网络",
            ["drawer_sec_blender"] = "Blender 后台引擎",
            ["drawer_sec_pipeline"] = "输出目录与 Unity 自动装配",
            ["drawer_sec_guardrails"] = "AI 执行控制与高模保护",
            ["drawer_sec_update"] = "版本与更新",
            ["set_auto_start_mcp"] = "打开工程自动启动 MCP",
            ["set_mcp_port"] = "MCP HTTP 端口",
            ["set_auto_fallback_port"] = "端口被占用时自动顺延可用端口",
            ["set_tool_timeout"] = "单次调用超时（秒，0 = 不限时）",
            ["set_keep_alive_unfocused"] = "Unity 失焦后台时保持即时响应",
            ["set_auto_start_blender"] = "AI 调用时自动静默启动 Blender",
            ["set_blender_port"] = "Blender 守护进程端口",
            ["set_blender_exe"] = "Blender 可执行路径（留空自动检测）",
            ["set_preview_res"] = "无头预览图分辨率",
            ["set_preview_samples"] = "无头预览图 Cycles 采样数",
            ["set_output_folder"] = "默认模型输出目录（Assets/...）",
            ["set_default_collider"] = "默认自动碰撞体类型",
            ["set_default_rig"] = "默认骨骼 Rig 类型",
            ["set_auto_uv"] = "缺失 UV 时自动展开（高模 >8 万面自动跳过）",
            ["set_bake_procedural"] = "自动烘焙程序化材质贴图",
            ["set_bake_res"] = "贴图烘焙分辨率",
            ["set_auto_animator"] = "有动画时自动生成 Animator 状态机",
            ["set_auto_prefab"] = "自动装配 Prefab",
            ["set_auto_spawn"] = "导出后自动摆放到当前场景",
            ["set_reuse_instance"] = "重复导出时原地更新场景已有实例",
            ["set_keep_blend"] = "保留 .blend 源工程备份",
            ["set_max_poly_warn"] = "面数预警阈值（三角面，0 = 关闭，不拦截）",
            ["set_auto_decimate"] = "超阈值时导出前自动减面（谨慎开启）",
            ["set_protect_mats"] = "保护已有 .mat 材质不被重复导出覆盖",
            ["set_allow_python"] = "允许 AI 执行自由 Python 脚本（blender_execute_python）",
            ["set_restrict_output"] = "限制 AI 仅写入默认输出目录内部",
            ["set_verbose_logs"] = "在 Console 输出详细调试日志",
            ["set_auto_check_update"] = "启动编辑器时自动检查更新",
            ["set_apply_restart"] = "应用端口并重启服务",

            ["btn_choose_folder"] = "选择文件夹...",
            ["btn_rescan_blender"] = "重新扫描",
            ["btn_download_blender"] = "下载 Blender LTS ↗",
            ["msg_folder_outside_assets"] = "请选择当前 Unity 工程 Assets 目录内的文件夹。",
            ["msg_blender_found"] = "已检测到 Blender：{0}",
            ["msg_blender_not_found"] = "未在本机检测到 Blender，请点击「下载 Blender LTS」安装或手动浏览选择。",

            ["msg_scene_reset"] = "已清空后台 Blender 场景",
            ["msg_preview_rendered"] = "无头预览图已生成：{0}",
            ["msg_preview_empty"] = "当前后台 Blender 场景暂无网格模型，请先让 AI 建模后再渲染预览图。",
            ["msg_rendering"] = "渲染中...",
            ["msg_starting"] = "启动中...",
            ["msg_assets_refreshed"] = "Unity 资产数据库已刷新",
            ["msg_server_restarted"] = "MCP 服务已重启：{0}",
            ["msg_upm_updated"] = "UPM 更新完成（v{0}），Unity 正在重载插件...",
            ["msg_upm_failed"] = "UPM 更新失败：{0}",
            ["msg_defaults_restored"] = "已恢复默认插件设置",
            ["card_preview_title"] = "最近一次无头预览图",
            ["btn_reveal_file"] = "在文件夹中显示",
            ["btn_reset_defaults"] = "恢复默认设置"
        };

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["window_title"] = "Unity Blender MCP",
            ["status_running"] = "Running",
            ["status_stopped"] = "Stopped",
            ["copy_url_tooltip"] = "Copy MCP URL",
            ["copied_url"] = "Copied MCP URL to clipboard",
            ["copied_http_cfg"] = "Copied Streamable HTTP MCP config",
            ["copied_stdio_cfg"] = "Copied Stdio bridge MCP config",
            ["copied_script_path"] = "Copied mcp_server.py path",
            ["copied_logs"] = "Copied logs to clipboard",
            ["wrote_mcp_json"] = "Wrote .mcp.json to Unity project root",
            ["settings_tooltip"] = "Open Settings Drawer",
            ["toggle_server_tooltip"] = "Start or stop Unity MCP server",

            ["tab_workspace"] = "Workspace",
            ["tab_ai_config"] = "AI Setup",
            ["tab_tools"] = "MCP Tools",
            ["tab_logs"] = "Activity",

            ["update_available"] = "New version v{0} available (current v{1})",
            ["update_now"] = "Update via UPM",
            ["update_view"] = "GitHub",
            ["update_checking"] = "Checking for updates...",
            ["update_up_to_date"] = "Up to date (v{0})",
            ["update_failed"] = "Update check failed: {0}",
            ["update_started"] = "Triggered Unity Package Manager update...",
            ["check_update"] = "Check Update",

            ["card_unity_title"] = "Unity MCP Server",
            ["card_unity_sub"] = "Unified project MCP endpoint with auto multi-project registry",
            ["card_blender_title"] = "Headless Blender Engine",
            ["card_blender_sub"] = "Silent background modeling — no need to open Blender manually",
            ["card_quick_title"] = "Quick Actions",
            ["card_quick_sub"] = "One-click scene & asset workflow shortcuts",

            ["label_project"] = "Project",
            ["label_unity_ver"] = "Unity Version",
            ["label_pipeline"] = "Render Pipeline",
            ["label_mcp_port"] = "MCP Port",
            ["label_blender_state"] = "Daemon State",
            ["label_blender_ver"] = "Blender Version",
            ["label_blender_exe"] = "Executable",
            ["label_blender_ready"] = "Running in Background",
            ["label_blender_standby"] = "Standby (Auto-starts silently on first AI call)",
            ["label_blender_missing"] = "Blender not auto-detected. Set blender.exe path in Settings.",

            ["btn_warmup_blender"] = "Warm Up Blender",
            ["btn_restart_blender"] = "Restart Daemon",
            ["btn_stop_blender"] = "Stop Daemon",
            ["btn_open_gui"] = "Open in Blender GUI",
            ["btn_browse"] = "Browse...",
            ["btn_reset_scene"] = "Reset Blender Scene",
            ["btn_render_preview"] = "Render Preview PNG",
            ["btn_open_output"] = "Reveal Output Folder",
            ["btn_refresh_assets"] = "Refresh Assets",
            ["btn_copy"] = "Copy",
            ["btn_copy_config"] = "Copy JSON Config",
            ["btn_write_mcp_json"] = "Write Project .mcp.json",
            ["btn_copy_script"] = "Copy Bridge Script Path",
            ["btn_clear"] = "Clear",
            ["btn_copy_all"] = "Copy All",

            ["ai_http_title"] = "Streamable HTTP (Recommended)",
            ["ai_http_badge"] = "Zero-Dependency · Direct",
            ["ai_http_desc"] = "Works directly with Antigravity, Cursor, Claude Code, Windsurf, and VS Code without external Python.",
            ["ai_stdio_title"] = "Python Stdio Multi-Project Bridge",
            ["ai_stdio_badge"] = "Dynamic Project Switching",
            ["ai_stdio_desc"] = "Ideal for Claude Desktop or one global MCP entry that switches across open Unity projects by name.",
            ["ai_prompt_title"] = "Example Prompt",
            ["ai_prompt_body"] = "\"Connect to this Unity project's modeling MCP. Build a sci-fi energy sword with glowing runes plus Idle and Slash animations, export as FBX into Unity with materials, Prefab, and Animator Controller ready.\"",
            ["ai_preview_title"] = "Config Preview",
            ["ai_mode_http"] = "HTTP Direct",
            ["ai_mode_stdio"] = "Stdio Project",
            ["ai_mode_stdio_global"] = "Stdio Global",

            ["tools_search_placeholder"] = "Search tools by name or description...",
            ["tools_count_fmt"] = "{0} built-in MCP tools",
            ["tools_params"] = "Parameters",
            ["tools_no_params"] = "No required parameters",

            ["logs_search_placeholder"] = "Filter activity logs...",
            ["logs_empty"] = "No MCP calls yet. Live tool calls from your AI client will appear here.",

            ["footer_calls"] = "Calls",
            ["footer_ok"] = "OK",
            ["footer_blender_on"] = "Blender Active",
            ["footer_blender_off"] = "Blender Standby",
            ["footer_github"] = "GitHub",

            ["drawer_title"] = "Settings",
            ["drawer_sec_server"] = "MCP Server & Network",
            ["drawer_sec_blender"] = "Headless Blender Engine",
            ["drawer_sec_pipeline"] = "Output & Auto-Assembly Pipeline",
            ["drawer_sec_guardrails"] = "AI Guardrails & High-Poly Controls",
            ["drawer_sec_update"] = "Version & Updates",
            ["set_auto_start_mcp"] = "Auto-start MCP on Editor Load",
            ["set_mcp_port"] = "MCP HTTP Port",
            ["set_auto_fallback_port"] = "Auto-fallback to Next Free Port",
            ["set_tool_timeout"] = "Tool Call Timeout (sec, 0 = Unlimited)",
            ["set_keep_alive_unfocused"] = "Keep Responsive While Editor Unfocused",
            ["set_auto_start_blender"] = "Auto-start Blender on Demand",
            ["set_blender_port"] = "Blender Daemon Port",
            ["set_blender_exe"] = "Blender Path (empty = auto-detect)",
            ["set_preview_res"] = "Headless Preview Resolution",
            ["set_preview_samples"] = "Headless Preview Cycles Samples",
            ["set_output_folder"] = "Default Output Folder (Assets/...)",
            ["set_default_collider"] = "Default Auto Collider",
            ["set_default_rig"] = "Default Rig Type",
            ["set_auto_uv"] = "Auto-unwrap Missing UVs (skips >80k tris)",
            ["set_bake_procedural"] = "Auto-bake Procedural Materials",
            ["set_bake_res"] = "Bake Resolution",
            ["set_auto_animator"] = "Auto-build Animator Controller",
            ["set_auto_prefab"] = "Auto-create Prefab",
            ["set_auto_spawn"] = "Auto-spawn in Active Scene",
            ["set_reuse_instance"] = "Reuse Existing Scene Instance on Re-export",
            ["set_keep_blend"] = "Keep .blend Source Backup",
            ["set_max_poly_warn"] = "Polycount Warning Threshold (tris, 0 = off)",
            ["set_auto_decimate"] = "Auto-Decimate Over Budget (opt-in)",
            ["set_protect_mats"] = "Protect Existing .mat Assets on Re-export",
            ["set_allow_python"] = "Allow AI Freeform Python (blender_execute_python)",
            ["set_restrict_output"] = "Restrict AI Output to Default Output Folder",
            ["set_verbose_logs"] = "Verbose Console Logging",
            ["set_auto_check_update"] = "Auto-check Updates on Startup",
            ["set_apply_restart"] = "Apply Port & Restart Server",

            ["btn_choose_folder"] = "Choose Folder...",
            ["btn_rescan_blender"] = "Rescan",
            ["btn_download_blender"] = "Download Blender LTS ↗",
            ["msg_folder_outside_assets"] = "Please select a folder inside this Unity project's Assets directory.",
            ["msg_blender_found"] = "Detected Blender: {0}",
            ["msg_blender_not_found"] = "Blender not found. Click 'Download Blender LTS' or browse manually.",

            ["msg_scene_reset"] = "Headless Blender scene reset.",
            ["msg_preview_rendered"] = "Headless preview rendered: {0}",
            ["msg_preview_empty"] = "No mesh objects in headless Blender yet. Ask AI to model something first.",
            ["msg_rendering"] = "Rendering...",
            ["msg_starting"] = "Starting...",
            ["msg_assets_refreshed"] = "Unity AssetDatabase refreshed.",
            ["msg_server_restarted"] = "MCP Server restarted: {0}",
            ["msg_upm_updated"] = "UPM updated to v{0}. Reloading scripts...",
            ["msg_upm_failed"] = "UPM update failed: {0}",
            ["msg_defaults_restored"] = "Restored default settings.",
            ["card_preview_title"] = "Latest Headless Preview",
            ["btn_reveal_file"] = "Reveal in Explorer",
            ["btn_reset_defaults"] = "Reset Defaults"
        };
    }
}
