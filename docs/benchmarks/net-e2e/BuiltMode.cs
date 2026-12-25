using System;
using System.Diagnostics;
using System.Linq;
using ACE.Entity;
using ACE.Entity.Enum;
using ACE.Server.Network.GameMessages;
using ACE.Server.Network.GameMessages.Messages;
namespace NetE2E
{
    /// <summary>What one frequent message costs from its constructor to the socket, sent to 1 or 4 sessions.</summary>
    public static class BuiltMode
    {
        public static void Run(string[] args)
        {
            int n = (int)U.Arg(args, "n", 20000);
            foreach (int k in new[] { 1, 4 })
            foreach (var (name, make) in new (string, Func<GameMessage>)[] {
                ("sound, 16 B", () => new GameMessageSound(new ObjectGuid(0x80000001), Sound.Attack1, 1f)),
                ("script, 16 B", () => new GameMessageScript(new ObjectGuid(0x80000001), PlayScript.Launch, 1f)),
                ("chat, 60 B (not built that way)", () => new GameMessageSystemChat("01234567890123456789012345678901234567890123456789", ChatMessageType.Broadcast)) })
            {
                var cs = Env.NewClients(k); foreach (var c in cs) { c.S.TickOutbound(); Env.PushTimers(c); c.Drain(); }
                uint[] trim = cs.Select(_ => 2u).ToArray();
                double[] mk = new double[7], tot = new double[7], ns = new double[7];
                for (int r = -4; r < 7; r++)
                {
                    long bm = 0, bt = 0, t = 0;
                    for (int i = 0; i < n; i++)
                    {
                        long a0 = GC.GetAllocatedBytesForCurrentThread(), t0 = Stopwatch.GetTimestamp();
                        var m = make();
                        long a1 = GC.GetAllocatedBytesForCurrentThread();
                        for (int j = 0; j < k; j++) { cs[j].Net.EnqueueSend(m); Acc.NextSend(cs[j].Net) = default; cs[j].Net.Update(); }
                        long a2 = GC.GetAllocatedBytesForCurrentThread(); t += Stopwatch.GetTimestamp() - t0;
                        bm += a1 - a0; bt += a2 - a0;
                        if ((i & 31) == 0) for (int j = 0; j < k; j++) { uint cur = cs[j].CurSeq; while (trim[j] + 8 < cur) cs[j].Cache.TryRemove(trim[j]++); }
                    }
                    if (r >= 0) { mk[r] = (double)bm / n; tot[r] = (double)bt / n; ns[r] = U.Ns(t) / n; }
                }
                Console.WriteLine($"  {name,-34} to {k}: made {mk.OrderBy(x => x).ElementAt(3),6:F1} B, made and sent {tot.OrderBy(x => x).ElementAt(3),7:F1} B, {ns.OrderBy(x => x).ElementAt(3),6:F0} ns");
                foreach (var c in cs) Env.Remove(c);
            }
        }
    }
}
