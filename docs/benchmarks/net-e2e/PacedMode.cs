using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;

using ACE.Server.Network;
using ACE.Server.Network.Managers;

namespace NetE2E
{
    /// <summary>
    /// The e2e mode with the datagrams sent at a fixed rate, so that the listener waits for each one as it does in a server:
    /// a real client socket sends to the real C2S listener port, and the real ConnectionListener does everything else.
    /// </summary>
    public static class PacedMode
    {
        [StructLayout(LayoutKind.Sequential)] struct Timespec { public long Sec; public long Nsec; }
        [DllImport("libc")] static extern int clock_gettime(int clk, out Timespec ts);
        static double ThreadCpuMs() { clock_gettime(3 /* CLOCK_THREAD_CPUTIME_ID */, out var ts); return ts.Sec * 1000.0 + ts.Nsec / 1e6; }

        public static void Run(string[] args)
        {
            double seconds = U.Arg(args, "secs", 8);
            U.H($"(paced) INBOUND END TO END through the REAL ConnectionListener, datagrams sent at a fixed rate, {seconds:F0} s per row");
            Console.WriteLine("    receive-side CPU = process CPU minus the sender thread's CPU (the sender spins between datagrams); bytes likewise.");
            Console.WriteLine($"{"datagram",-30} {"rate/s",7} {"sent",7} | {"recv-side B/dgram",18} {"recv-side CPU us/dgram",23} {"recv-side CPU ms/s",19}");
            {
                // the process with no datagrams: the sender spins and sends nothing
                var p0 = Environment.CpuUsage.TotalTime; double th0 = ThreadCpuMs(); var sw = Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < seconds) Thread.SpinWait(8);
                Console.WriteLine($"{"(no datagrams)",-30} {0,7} {0,7} | {"",18} {"",23} {((Environment.CpuUsage.TotalTime - p0).TotalMilliseconds - (ThreadCpuMs() - th0)) / sw.Elapsed.TotalSeconds,19:F1}");
            }
            foreach (int rate in new[] { 2000, 10000 })
                foreach (var (kind, name) in new[] { (InKind.AckEnc, "ack-only, encrypted"), (InKind.Action64, "one action fragment (64 B)") })
                    for (int r = -1; r < 2; r++)
                    {
                        int cnt = (int)(rate * (r < 0 ? 2 : seconds));
                        var b = InboundMode.Build(kind, cnt, 0); var c = b.C; var net = c.Net; int stride = b.Stride;
                        var dst = Env.L0.ListenerEndpoint; var queue = NetworkManager.InboundMessageQueue;
                        long crc0 = NetworkStatistics.C2S_CRCErrors_Aggregate;
                        long gap = Stopwatch.Frequency / rate;
                        long tot0 = GC.GetTotalAllocatedBytes(true), my0 = GC.GetAllocatedBytesForCurrentThread();
                        var p0 = Environment.CpuUsage.TotalTime; double th0 = ThreadCpuMs(); long t0 = Stopwatch.GetTimestamp();
                        for (int i = 0; i < cnt; i++)
                        {
                            long due = t0 + i * gap;
                            while (Stopwatch.GetTimestamp() < due) Thread.SpinWait(8);
                            c.Sock.SendTo(b.Flat, i * stride, stride, SocketFlags.None, dst);
                            if ((i & 31) == 31) queue.RunActions();
                        }
                        var deadline = Stopwatch.StartNew();
                        while (Acc.LastRecvSeq(net) != (uint)cnt + 1) { Thread.Yield(); if (deadline.ElapsedMilliseconds > 5000) throw new Exception($"paced stalled at {Acc.LastRecvSeq(net)} of {cnt + 1}"); }
                        long t1 = Stopwatch.GetTimestamp(); double th1 = ThreadCpuMs(); var p1 = Environment.CpuUsage.TotalTime;
                        long my1 = GC.GetAllocatedBytesForCurrentThread(), tot1 = GC.GetTotalAllocatedBytes(true);
                        queue.RunActions();
                        if (NetworkStatistics.C2S_CRCErrors_Aggregate != crc0) throw new Exception("CRC errors");
                        double recvCpuMs = (p1 - p0).TotalMilliseconds - (th1 - th0);
                        if (r >= 0)
                            Console.WriteLine($"{name,-30} {rate,7} {cnt,7} | {(double)((tot1 - tot0) - (my1 - my0)) / cnt,18:F1} {recvCpuMs * 1000 / cnt,23:F2} {recvCpuMs / (U.Ns(t1 - t0) / 1e9),19:F1}");
                        Env.Remove(c);
                        Thread.Sleep(300);
                    }
        }
    }
}
