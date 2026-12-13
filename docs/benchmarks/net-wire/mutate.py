#!/usr/bin/env python3
"""Plants one fault at a time in a copy of the master source, builds it, and runs wirerig on it.

A fault counts as caught when the rig's own checks fail, or when its dump differs from the dump of the
unchanged build. usage: mutate.py [name ...]   (no names: all of them)
"""
import os
import shutil
import subprocess
import sys

ROOT = '/home/user/ace-wire'
BASE = f'{ROOT}/src-base'
MUT = f'{ROOT}/src-mut'
NET = 'Source/ACE.Server/Network'
RIG = '/home/user/ace-lt/tools/wirerig/bin/Release/net10.0/wirerig.dll'
BIN = 'Source/ACE.Server/bin/Release/net10.0'
ARGS = ['60', '400', '1']

# name, file, old, new, which occurrence (0 = the only one)
MUTANTS = [
    ('fragment queue written as 0', 'MessageFragment.cs',
     'fragment.Header.Queue = (ushort)Message.Group;', 'fragment.Header.Queue = 0;', 0),
    ('fragment data copied from one byte early', 'MessageFragment.cs',
     'Buffer.BlockCopy(Message.Data.GetBuffer(), position, data, 0, dataToSend);',
     'Buffer.BlockCopy(Message.Data.GetBuffer(), position > 0 ? position - 1 : 0, data, 0, dataToSend);', 0),
    ('fragment count wrong for a multiple of 448', 'MessageFragment.cs',
     'Count = (ushort)(Math.Ceiling((double)DataLength / PacketFragment.MaxFragmentDataSize));',
     'Count = (ushort)(DataLength / PacketFragment.MaxFragmentDataSize + 1);', 0),
    ('checksum leaves out the optional headers beside fragments', 'ServerPacket.cs',
     'payloadChecksum += Hash32.Calculate(body, (int)Data.Length);',
     'if (Fragments.Count == 0) payloadChecksum += Hash32.Calculate(body, (int)Data.Length);', 0),
    ('retransmission without the flag', 'NetworkSession.cs',
     'cachedPacket.Header.Flags |= PacketHeaderFlags.Retransmission;', 'cachedPacket.Header.Flags |= 0;', 0),
    ('retransmission summed without its key', 'ServerPacket.cs',
     'Header.Checksum = headerChecksum + (payloadChecksum ^ issacXor);',
     'Header.Checksum = headerChecksum + (payloadChecksum ^ (Header.HasFlag(PacketHeaderFlags.Retransmission) ? 0u : issacXor));', 0),
    ('an ack on its own takes a new sequence', 'NetworkSession.cs',
     'if (packet.Header.Flags == PacketHeaderFlags.AckSequence || isNak || isRejectRetransmit)',
     'if (isNak || isRejectRetransmit)', 0),
    ('header time one second on', 'NetworkSession.cs',
     'packet.Header.Time = (ushort)Timers.PortalYearTicks;', 'packet.Header.Time = (ushort)(Timers.PortalYearTicks + 1);', 0),
    ('header iteration 2', 'NetworkSession.cs',
     'packet.Header.Iteration = 0x01;', 'packet.Header.Iteration = 0x02;', 0),
    ('packets kept for retransmission from sequence 3', 'NetworkSession.cs',
     'if (packet.Header.Sequence >= 2u && !isNak && !isRejectRetransmit)',
     'if (packet.Header.Sequence >= 3u && !isNak && !isRejectRetransmit)', 0),
    ('queue 9 packed like the other queues', 'NetworkSession.cs',
     'if (fragmentSkipped && group == GameMessageGroup.UIQueue)',
     'if (fragmentSkipped && group == GameMessageGroup.QueueMax)', 0),
    ('holding time always 0', 'NetworkSession.cs',
     'packet.DataWriter.Write((float)Stopwatch.GetElapsedTime(bundle.ClientTimeReceived).TotalSeconds);',
     'packet.DataWriter.Write(0f);', 0),
    ('packets kept 60 seconds, not 120', 'NetworkSession.cs',
     'private const int cachedPacketRetentionTime = 120;', 'private const int cachedPacketRetentionTime = 60;', 0),
    ('ack value one too high', 'NetworkSession.cs',
     'packet.DataWriter.Write(lastReceivedPacketSequence);', 'packet.DataWriter.Write(lastReceivedPacketSequence + 1);', 0),
    ('time sync without its fraction', 'NetworkSession.cs',
     'packet.DataWriter.Write(Timers.PortalYearTicks);', 'packet.DataWriter.Write(Math.Floor(Timers.PortalYearTicks));', 0),
    ('optional headers not taken off the room for fragments', 'NetworkSession.cs',
     'availableSpace -= (int)packet.Data.Length;', 'availableSpace -= 0;', 1),
    ('fragments flag only on a packet with fragments', 'NetworkSession.cs',
     '                EnqueueSend(packet);',
     '                if (packet.Fragments.Count == 0) packetHeader.Flags &= ~PacketHeaderFlags.BlobFragments;\n                EnqueueSend(packet);', 0),
    ('N.0c fixed: the tail of a multiple of 448 has its real size', 'MessageFragment.cs',
     'public int TailSize => PacketFragmentHeader.HeaderSize + (DataLength % PacketFragment.MaxFragmentDataSize);',
     'public int TailSize => PacketFragmentHeader.HeaderSize + (DataLength % PacketFragment.MaxFragmentDataSize == 0 ? PacketFragment.MaxFragmentDataSize : DataLength % PacketFragment.MaxFragmentDataSize);', 0),
    ('always sent from the first socket', 'NetworkSession.cs',
     'var socket = (session.EndPointS2C is null) ? connectionC2S.Socket : connectionS2C.Socket;',
     'var socket = connectionC2S.Socket;', 0),
    ('repeated connect request goes through the queue', 'NetworkSession.cs',
     'SendPacketRaw(connectRequest);', 'packetQueue.Enqueue(connectRequest);', 0),
    ('an ack on its own gets an encrypted checksum', 'NetworkSession.cs',
     'currentBundle.SendAck = true;', 'currentBundle.SendAck = true; currentBundle.EncryptedChecksum = true;', 0),
    ('ack removes the acknowledged sequence too', 'NetworkSession.cs',
     'var removalList = cachedPackets.Keys.Where(x => x < sequence);',
     'var removalList = cachedPackets.Keys.Where(x => x <= sequence);', 0),
]


def run(cmd, **kw):
    return subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, **kw)


def main():
    wanted = sys.argv[1:]
    env = dict(os.environ, MSBUILDDISABLENODEREUSE='1')

    if not os.path.isdir(MUT):
        shutil.copytree(BASE, MUT, symlinks=True)

    base_dump = f'{ROOT}/dumps/base-1.dump'
    print(f'{"fault":62} {"own checks":>12} {"dump":>10}', flush=True)

    missed = 0
    for name, file, old, new, occurrence in MUTANTS:
        if wanted and not any(w in name for w in wanted):
            continue
        path = f'{MUT}/{NET}/{file}'
        original = open(path, newline='').read()
        try:
            count = original.count(old)
            if (occurrence == 0 and count != 1) or count < max(occurrence, 1):
                print(f'{name:62} the text to change occurs {count} times', flush=True)
                missed += 1
                continue
            at = -1
            for _ in range(max(occurrence, 1)):
                at = original.index(old, at + 1)
            open(path, 'w', newline='').write(original[:at] + new + original[at + len(old):])

            build = run(['dotnet', 'build', 'Source/ACE.Server/ACE.Server.csproj', '-c', 'Release', '-v', 'q', '-nologo'], cwd=MUT, env=env)
            if 'Build succeeded' not in build.stdout:
                print(f'{name:62} DID NOT BUILD\n{build.stdout[-1500:]}', flush=True)
                missed += 1
                continue

            dump = f'{ROOT}/dumps/mutant.dump'
            rig = run(['dotnet', RIG, f'{MUT}/{BIN}', dump] + ARGS, cwd=ROOT, timeout=600)
            result = [l for l in rig.stdout.splitlines() if l.startswith('RESULT')]
            if not result:
                checks = 'CRASH: ' + (rig.stdout.strip().splitlines() or ['no output'])[0][:120]
                failed = True
            else:
                failed = 'FAILURES' in result[0]
                checks = result[0].split()[1] if failed else 'pass'
            same = os.path.exists(dump) and run(['cmp', '-s', base_dump, dump]).returncode == 0
            caught = failed or not same
            if not caught:
                missed += 1
            first = next((l.strip() for l in rig.stdout.splitlines() if l.startswith('  line')), '')
            print(f'{name:62} {checks:>12} {"same" if same else "differs":>10}{"" if caught else "   NOT CAUGHT"}', flush=True)
            if first:
                print(f'    {first[:170]}', flush=True)
        finally:
            open(path, 'w', newline='').write(original)

    print(f'not caught: {missed}', flush=True)


if __name__ == '__main__':
    main()
