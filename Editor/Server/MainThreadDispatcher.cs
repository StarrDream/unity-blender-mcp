using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEditor;

namespace UnityBlenderMcp.Editor.Server
{
    /// <summary>
    /// Marshals calls from background HTTP listener threads onto the Unity Editor main thread.
    /// </summary>
    [InitializeOnLoad]
    public static class MainThreadDispatcher
    {
        private static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();
        private static readonly int MainThreadId;

        static MainThreadDispatcher()
        {
            MainThreadId = Thread.CurrentThread.ManagedThreadId;
            EditorApplication.update -= Pump;
            EditorApplication.update += Pump;
        }

        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == MainThreadId;

        private static void Pump()
        {
            int processed = 0;
            while (processed < 32 && Queue.TryDequeue(out var action))
            {
                processed++;
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogException(ex);
                }
            }
        }

        public static void Enqueue(Action action)
        {
            if (action == null) return;
            if (IsMainThread)
            {
                action();
                return;
            }
            Queue.Enqueue(action);
        }

        public static T InvokeSync<T>(Func<T> func, int timeoutMs = 180000)
        {
            if (IsMainThread)
                return func();

            T result = default;
            Exception captured = null;
            using (var done = new ManualResetEventSlim(false))
            {
                Queue.Enqueue(() =>
                {
                    try
                    {
                        result = func();
                    }
                    catch (Exception ex)
                    {
                        captured = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                });

                if (!done.Wait(timeoutMs))
                    throw new TimeoutException($"Unity main-thread call timed out after {timeoutMs}ms.");
            }

            if (captured != null)
                throw new InvalidOperationException(captured.Message, captured);

            return result;
        }
    }
}
