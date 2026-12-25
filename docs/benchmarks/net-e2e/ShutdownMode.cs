using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace NetE2E
{
    /// <summary>What the real listeners do when they are shut down, and when their socket is closed under them.</summary>
    public static class ShutdownMode
    {
        static int ListenerThreads() => Directory.GetDirectories("/proc/self/task").Count(d => { try { return File.ReadAllText(d + "/comm").StartsWith("Connection List"); } catch { return false; } });

        public static void Run(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Console.WriteLine($"UNHANDLED: {e.ExceptionObject.GetType().Name}: {((Exception)e.ExceptionObject).Message}");
            Console.WriteLine($"listener threads at start: {ListenerThreads()}");
            var sw = Stopwatch.StartNew();
            Env.L0.Shutdown();
            while (ListenerThreads() > 1 && sw.ElapsedMilliseconds < 3000) Thread.Sleep(1);
            Console.WriteLine($"L0.Shutdown(): listener threads {ListenerThreads()} after {sw.ElapsedMilliseconds} ms");
            Thread.Sleep(500);
            sw.Restart(); var p0 = Environment.CpuUsage.TotalTime;
            Env.L1.Socket.Close();
            while (ListenerThreads() > 0 && sw.ElapsedMilliseconds < 3000) Thread.Sleep(1);
            Console.WriteLine($"L1.Socket.Close() without Shutdown(): listener threads {ListenerThreads()} after {sw.ElapsedMilliseconds} ms");
            Thread.Sleep(2000);
            Console.WriteLine($"process CPU in the 2 s after it: {(Environment.CpuUsage.TotalTime - p0).TotalMilliseconds:F0} ms");
            var log = Path.Combine(AppContext.BaseDirectory, "logs", "ACE_Log.txt");
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var rd = new StreamReader(fs);
            foreach (var line in rd.ReadToEnd().Split('\n').Where(l => l.Contains("ConnectionListener") && !l.Contains("ctor") && !l.Contains("Binding")))
                Console.WriteLine("  log: " + line.Trim());
        }
    }
}
