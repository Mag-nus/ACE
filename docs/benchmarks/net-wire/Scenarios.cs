static class Scenarios
{
    static int count;

    static void Run(string name, Action<Peer> body, bool handshake = true, double? ticks = null)
    {
        Rig.Line($"# {name}");
        count++;
        var p = new Peer(name, (ulong)count, ticks ?? 211_000_000.25 + count * 1000);
        if (handshake) p.Handshake();
        body(p);
        p.Finish();
    }

    /// <summary>Sends n messages of 50 bytes, one a packet: after a handshake they are the packets 2 .. n+1</summary>
    static void Packets(Peer p, int n)
    {
        for (var i = 0; i < n; i++)
        {
            p.Msg(1, 50);
            p.Expect(p.Update(), 1, "one small message");
        }
    }

    public static void Scripted()
    {
        Run("one small message", p =>
        {
            p.Msg(1, 60);
            p.Expect(p.Update(), 1, "one message of 60 bytes");
        });

        Run("six small messages share a packet", p =>
        {
            for (var i = 0; i < 6; i++) p.Msg(3, 30 + i * 7);
            p.Expect(p.Update(), 1, "six small messages");
        });

        Run("ten messages of 100 bytes, four to a packet", p =>
        {
            for (var i = 0; i < 10; i++) p.Msg(1, 100);
            p.Expect(p.Update(), 3, "ten messages of 100 bytes");
        });

        Run("one queue an update, lowest first", p =>
        {
            p.Msg(3, 100); p.Msg(1, 50); p.Msg(9, 70); p.Msg(1, 20); p.Msg(11, 5);
            p.Expect(p.Update(), 1, "queue 1");
            p.Expect(p.Update(), 1, "queue 3");
            p.Msg(1, 33);
            p.Expect(p.Update(), 1, "queue 1 again, ahead of 9 and 11");
            p.Expect(p.Update(), 1, "queue 9");
            p.Expect(p.Update(), 1, "queue 11");
        });

        Run("1,500 bytes and three small ones after it", p =>
        {
            p.Msg(1, 1500); p.Msg(1, 30); p.Msg(1, 40); p.Msg(1, 50);
            p.Expect(p.Update(), 4, "three full fragments, then the tail with the small ones");
        });

        Run("a small one ahead of 1,500 bytes: the tail goes first", p =>
        {
            p.Msg(1, 30); p.Msg(1, 1500); p.Msg(1, 40);
            p.Expect(p.Update(), 4, "the small ones with the tail, then three full fragments");
        });

        Run("the sizes around a fragment, each alone", p =>
        {
            foreach (var size in new[] { 1, 4, 5, 431, 432, 447, 448, 449, 463, 464, 465, 880, 895, 896, 897, 912, 1343, 1344, 1345, 2240, 4480 })
            {
                p.Msg(1, size, size % 3);
                p.Expect(p.Update(), (size + 447) / 448, $"a message of {size} bytes");
            }
        });

        // bugs-network N.0c: the tail of an exact multiple of 448 is taken for an empty fragment, so it is added to a
        // packet that has no room for it. The send path under test has to keep that, byte for byte.
        Run("a multiple of 448 bytes behind another message (N.0c)", p =>
        {
            p.Msg(1, 100); p.Msg(1, 896);
            p.Update();
            p.Msg(1, 400); p.Msg(1, 1344); p.Msg(1, 20);
            p.Update();
            p.Msg(0, 896);
            p.Update(ack: true);
        });

        Run("queue 9 keeps its order where queue 1 fills the gaps", p =>
        {
            p.Msg(9, 300); p.Msg(9, 300); p.Msg(9, 20); p.Msg(9, 100);
            p.Expect(p.Update(), 3, "queue 9");
            p.Msg(1, 300); p.Msg(1, 300); p.Msg(1, 20); p.Msg(1, 100);
            p.Expect(p.Update(), 2, "queue 1");
            p.Msg(9, 449); p.Msg(9, 20); p.Msg(9, 460); p.Msg(9, 600); p.Msg(9, 8);
            p.Update();
        });

        Run("an ack on its own", p =>
        {
            p.Plain();
            p.Expect(p.Update(ack: true), 1, "the ack");
            p.Plain(); p.Plain();
            p.Expect(p.Update(ack: true), 1, "the second ack");
            p.Expect(p.Update(), 0, "no ack is due");
        });

        Run("a time sync, alone and with an ack", p =>
        {
            p.Expect(p.Update(sync: true), 1, "the time sync");
            p.Ticks += 20.5;
            p.Plain();
            p.Expect(p.Update(ack: true, sync: true), 1, "the ack with the time sync");
        });

        Run("an echo response", p =>
        {
            p.Echo(12.5f);
            p.Pause(30);
            p.Expect(p.Update(), 1, "the echo response");
            p.Echo(13f);
            p.Pause(20);
            p.Echo(14.25f);
            p.Pause(10);
            p.Expect(p.Update(send: false), 0, "held back");
            p.Expect(p.Update(ack: true, sync: true), 1, "one response for two requests, with an ack and a time sync");
        });

        Run("optional headers in a packet with messages of queue 0", p =>
        {
            p.Plain();
            p.Msg(0, 100); p.Msg(0, 30);
            p.Expect(p.Update(ack: true, sync: true), 1, "headers and two messages");
            p.Echo(3f);
            p.Msg(0, 1000);
            p.Expect(p.Update(ack: true), 3, "two full fragments, then the headers with the tail");
            p.Msg(0, 440); p.Msg(0, 440);
            p.Expect(p.Update(ack: true, sync: true), 3, "the headers leave no room for either message: a packet of headers, then one each");
            p.Msg(1, 80); p.Msg(0, 80);
            p.Expect(p.Update(), 1, "queue 0 first");
            p.Expect(p.Update(), 1, "then queue 1");
        });

        Run("headers and messages wait while sending is held back", p =>
        {
            p.Msg(1, 50);
            p.Expect(p.Update(send: false, ack: true, sync: true), 0, "held back");
            p.Echo(7f);
            p.Msg(1, 60);
            p.Expect(p.Update(send: false), 0, "held back");
            p.Refuse(40, 41);
            p.Expect(p.Update(send: false), 1, "a packet that is not from a bundle does not wait");
            p.Expect(p.Update(), 1, "queue 0: the three headers");
            p.Expect(p.Update(), 1, "queue 1: both messages");
        });

        Run("the packets that are not from a bundle", p =>
        {
            p.Referral();
            p.Expect(p.Update(), 1, "the referral");
            p.ServerSwitch();
            p.Expect(p.Update(), 1, "the server switch");
            p.Refuse(5, 6, 7);
            p.Expect(p.Update(), 1, "the refusal");
            p.Msg(1, 40);
            p.Refuse(9); p.ServerSwitch(); p.Referral(); p.Refuse();
            p.Expect(p.Update(ack: true), 5, "four of them, then the ack; the message waits for the next update");
        });

        Run("the handshake packets on their own: connect request three times", p =>
        {
            p.Handshake(resends: 2);
            p.Msg(1, 10);
            p.Expect(p.Update(), 1, "the first packet after the handshake");
        }, handshake: false);

        // NetworkManager.SendLoginRequestReject: the connect request, a character error, and one Update
        Run("a login refused: the connect request and a message in one update", p =>
        {
            p.ConnectRequest();
            p.Msg(9, 8, 2);
            p.Expect(p.Update(), 2, "the connect request and the message");
        }, handshake: false);

        Run("no handshake: the first packets of a session that never sent a connect request", p =>
        {
            p.Msg(1, 10);
            p.Update();
            p.Msg(1, 11);
            p.Update();
            p.Expect(p.Update(ack: true), 1, "an ack");
            p.Msg(1, 12);
            p.Update();
        }, handshake: false);

        Run("retransmissions", p =>
        {
            Packets(p, 5);                      // 2 .. 6
            p.Nak(1, 3);
            p.Nak(1, 3);
            p.Nak(3, 2, 4, 6);
            p.Nak(0, 1);
            p.Nak(0, 0);
            p.Nak(0, 7);
            p.Nak(2, 3, 99, 4);
            p.Nak(2, 5, 5);
            p.Expect(p.Update(), 4, "the four refusals");
            Packets(p, 1);                      // 7
            p.Nak(2, 7, 2);
        });

        Run("a large message, sent again fragment by fragment", p =>
        {
            p.Msg(5, 448 * 6 + 200); p.Msg(5, 90);
            p.Expect(p.Update(), 7, "seven packets");
            p.Nak(7, 8, 7, 6, 5, 4, 3, 2);
            p.Nak(1, 8);
        });

        Run("an echo response, an ack and a time sync, sent again", p =>
        {
            p.Echo(1.5f);
            p.Update();                         // 2
            p.Plain();
            p.Update(ack: true);                // an ack on its own: 2 again
            p.Update(sync: true);               // 3
            p.Nak(-1, 2, 3);
        });

        Run("the client's ack ends retransmission of what is below it", p =>
        {
            Packets(p, 5);                      // 2 .. 6
            p.Ack(5);
            p.Nak(2, 2, 3, 4, 5, 6);
            p.Expect(p.Update(), 1, "the refusal of 2, 3 and 4");
            p.Ack(100);
            p.Nak(0, 5, 6);
            // An ack on its own takes the sequence of the packet before it, which is no longer kept
            p.Plain();
            p.Update(ack: true);
            p.Nak(-1, 6);
            p.Update();
        });

        Run("packets older than 120 seconds are no longer kept", p =>
        {
            Packets(p, 3);                      // 2 .. 4
            p.Ticks += 100;
            Packets(p, 2);                      // 5, 6
            p.Ticks += 20;
            p.Expect(p.Update(prune: true), 0, "the prune at 120 seconds");
            p.Nak(5, 2, 3, 4, 5, 6);
            p.Ticks += 1;
            p.Expect(p.Update(), 0, "no prune without the gate");
            p.Nak(5, 2, 3, 4, 5, 6);
            p.Expect(p.Update(prune: true), 0, "the prune at 121 seconds");
            p.Nak(2, 2, 3, 4, 5, 6);
            p.Expect(p.Update(), 1, "the refusal");
        });

        // Across the wrap the session adds 65,535 and not 65,536, so a packet lasts one second longer
        Run("the same, across the wrap of the 16-bit time", p =>
        {
            Packets(p, 3);
            p.Ticks += 100;
            Packets(p, 2);
            p.Ticks += 21;
            p.Expect(p.Update(prune: true), 0, "the prune at 121 seconds");
            p.Nak(5, 2, 3, 4, 5, 6);
            p.Ticks += 1;
            p.Expect(p.Update(prune: true), 0, "the prune at 122 seconds");
            p.Nak(2, 2, 3, 4, 5, 6);
            p.Update();
        }, ticks: 65536.0 * 3000 + 65470.5);

        Run("the server asks the client for packets", p =>
        {
            p.Early(2);
            p.Expect(p.Update(), 0, "one packet missing is not asked for");
            p.Early(4);
            p.Expect(p.Update(), 1, "the request");
            p.Early(6, serverAsks: false);
            p.Expect(p.Update(), 0, "not twice within a second");
            p.Early(7);
            p.Msg(1, 20);
            p.Expect(p.Update(ack: true), 2, "the request and the ack");
            p.Update();
            p.CatchUp();
            p.Expect(p.Update(ack: true), 1, "the ack of everything");
        });

        Run("a bundle of 100 packets and more", p =>
        {
            p.Msg(4, 448 * 100 + 37);
            for (var i = 0; i < 40; i++) p.Msg(4, p.Rng.Between(1, 200), i % 3);
            p.Update();
            p.Nak(3, 50, 101, 102);
        });

        Run("the two ways to hand messages over", p =>
        {
            p.Enqueue(new[] { p.Message(1, 10), p.Message(2, 500), p.Message(1, 700, 1), p.Message(1, 5, 2) }, asEnumerable: true);
            p.Enqueue(new[] { p.Message(1, 10), p.Message(2, 500), p.Message(1, 700, 1), p.Message(1, 5, 2) });
            p.Update();
            p.Update();
        });

        Run("a message of no bytes", p =>
        {
            p.Empty(1);
            p.Msg(1, 60);
            p.Expect(p.Update(), 1, "a message after the update that threw");
            p.Empty(1, 60, 700);
            p.Empty(9, 30);
            p.Msg(1, 900);
            p.Msg(9, 20);
            p.Update();
            p.Update();
            p.Nak(2, 2, 3);
        });

        Run("messages built before their constructor", p =>
        {
            p.Enqueue(new[] { p.Message(1, 1, 3), p.Message(1, 16, 3), p.Message(1, 60, 3), p.Message(2, 447, 3), p.Message(2, 448, 3), p.Message(2, 449, 3) });
            p.Update();
            p.Update();
            p.Enqueue(new[] { p.Message(1, 2000, 3), p.Message(1, 30, 0), p.Message(1, 896, 3), p.Message(9, 500, 3), p.Message(9, 20, 3) }, asEnumerable: true);
            p.Update();
            p.Update();
            p.Nak(3, 2, 3, 5);
            var twice = p.Message(1, 700, 3);
            p.Enqueue(new[] { twice, p.Message(1, 40, 1), twice });
            p.Update();
        });

        SharedMessages();
    }

    /// <summary>EnqueueBroadcast hands one message object to many sessions, and nothing stops a caller handing it to one session twice.</summary>
    static void SharedMessages()
    {
        Rig.Line("# one message object for two sessions, and twice for one of them");
        var a = new Peer("shared a", (ulong)++count, 211_500_000.5);
        var b = new Peer("shared b", (ulong)++count, 211_500_000.5);
        a.Handshake();
        b.Handshake();

        var small = a.Message(1, 200, 2);
        var large = a.Message(1, 448 * 3 + 77, 1);
        a.Enqueue(new[] { small, large, small });
        b.Enqueue(new[] { large, small });
        a.Enqueue(new[] { large });
        a.Update();
        b.Update();

        var builtSmall = a.Message(1, 52, 3);
        var builtLarge = a.Message(1, 448 * 2 + 5, 3);
        a.Enqueue(new[] { builtSmall, builtLarge, builtSmall });
        b.Enqueue(new[] { builtLarge, builtSmall });
        a.Update();
        b.Update();
        b.Enqueue(new[] { small, large, large });
        b.Update();
        a.Nak(-1, 2, 3, 4);
        a.Finish();
        b.Finish();
    }

    static readonly int[] edges = { 1, 4, 431, 432, 433, 447, 448, 449, 463, 464, 465, 880, 895, 896, 897, 912, 1343, 1344, 1345, 1792, 2240 };

    static int Size(Rng r, int room)
    {
        var roll = r.Below(100);
        int size;
        if (roll < 40) size = r.Between(4, 60);
        else if (roll < 65) size = r.Between(61, 300);
        else if (roll < 75) size = r.Between(301, 447);
        else if (roll < 84) size = edges[r.Below(edges.Length)];
        else if (roll < 96) size = r.Between(449, 3000);
        else size = r.Between(3001, 20000);

        // No more in one bundle than the receiving socket's buffer is sure to hold
        return size > room ? r.Between(4, 60) : size;
    }

    public static void Random(int sessions, int steps, ulong seed)
    {
        for (var s = 0; s < sessions; s++)
        {
            Rig.Line($"# random session {s}");
            var seeds = new Rng(seed * 1_000_003 + (ulong)s);
            // Some sessions run across the wrap of the packet header's 16-bit time
            var ticks = s % 4 == 3 ? 65536.0 * seeds.Between(2000, 4000) + 65000 + seeds.Between(0, 500) : 150_000_000 + seeds.Between(0, 100_000_000) + seeds.Below(1000) / 1000.0;
            var p = new Peer($"random {s}", seeds.Next(), ticks);
            var r = p.Rng;

            p.Handshake(r.Chance(25) ? r.Between(1, 2) : 0);

            for (var step = 0; step < steps; step++)
            {
                var clock = r.Below(100);
                if (clock < 55) p.Ticks += r.Below(3000) / 1000.0;
                else if (clock < 85) { }
                else if (clock < 97) p.Ticks += r.Between(20, 90);
                else p.Ticks += r.Between(130, 400);

                var actions = r.Below(10) < 7 ? 1 : r.Between(0, 3);
                for (var a = 0; a < actions; a++)
                    Action(p, r);

                p.Update(send: !r.Chance(12), ack: r.Chance(15), sync: r.Chance(8), prune: r.Chance(6));
            }

            p.Finish();
        }
    }

    static void Action(Peer p, Rng r)
    {
        var roll = r.Below(100);

        if (roll < 55)
        {
            var many = r.Below(100);
            var n = many < 40 ? 1 : many < 75 ? r.Between(2, 4) : many < 95 ? r.Between(5, 12) : r.Between(13, 40);
            var main = r.Chance(20) ? 9 : r.Between(1, 11);
            var list = new List<RigMessage>(n);
            var added = new int[Peer.Groups];
            for (var i = 0; i < n; i++)
            {
                var where = r.Below(100);
                var group = where < 80 ? main : where < 95 ? r.Between(1, 11) : 0;
                var size = Size(r, 40_000 - p.PendingBytes(group) - added[group]);
                added[group] += size;
                if (list.Count > 0 && r.Chance(3))
                    list.Add(list[r.Below(list.Count)]);     // the same object a second time
                else
                    list.Add(p.Message(group, size, r.Below(4)));
            }
            p.Enqueue(list, asEnumerable: r.Chance(20));
        }
        else if (roll < 63) p.Echo(r.Below(100000) / 16f);
        else if (roll < 69) p.Plain();
        else if (roll < 77)
        {
            // Mostly near the newest packet, sometimes everything, sometimes nothing
            var last = p.LastSequence == uint.MaxValue ? 0 : p.LastSequence;
            var which = r.Below(10);
            p.Ack(which == 0 ? 0 : which == 1 ? last + 50 : (uint)Math.Max(0, (long)last - r.Below(12) + 2));
        }
        else if (roll < 89)
        {
            var last = p.LastSequence == uint.MaxValue ? 0 : p.LastSequence;
            var list = new uint[r.Chance(60) ? 1 : r.Between(2, 6)];
            for (var i = 0; i < list.Length; i++)
            {
                var which = r.Below(20);
                list[i] = which == 0 ? 0 : which == 1 ? 1 : which == 2 ? last + (uint)r.Between(1, 3)
                    : i > 0 && which == 3 ? list[i - 1]
                    : (uint)Math.Max(0, (long)last - r.Below(which < 12 ? 6 : 60));
            }
            p.Nak(-1, list);
        }
        else if (roll < 93)
        {
            if (p.HoldsEarlyPackets && r.Chance(60)) p.CatchUp();
            else p.Early(r.Between(2, 6), serverAsks: !r.Chance(20));
        }
        else if (roll < 95) p.Referral();
        else if (roll < 97) p.ServerSwitch();
        else p.Refuse(Enumerable.Range(0, r.Between(0, 5)).Select(_ => (uint)r.Below(500)).ToArray());
    }
}
