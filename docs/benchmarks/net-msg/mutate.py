#!/usr/bin/env python3
"""Plants one fault at a time in a copy of the changed source, builds it, and runs the checks on it.

Checks: msgrig dump against master's dump, msgrig race, wirerig (compiled with -p:Built=true) against master's dump,
and the unit tests. usage: mutate.py [name ...]   (no names: all of them)
"""
import os
import resource
import shutil
import subprocess
import sys

ROOT = '/home/user/ace-msg'
NEW = f'{ROOT}/src-new'
MUT = f'{ROOT}/src-mut'
NET = 'Source/ACE.Server/Network'
BIN = 'Source/ACE.Server/bin/Release/net10.0'
MSGRIG = '/home/user/ace-lt/tools/msgrig/bin/Release/net10.0/msgrig.dll'
WIRERIG = f'{ROOT}/wirerig-built/bin/Release/net10.0/wirerig.dll'
CONFIG_DIR = '/home/user/ace-lt/builds/abm4'      # a folder with a Config.js, for msgrig
DATS = '/home/user/ace-lt/dats/'
BASE_BIN = '/home/user/ace-wire/src-base/' + BIN
GM = 'GameMessages/GameMessage.cs'

# name, file, old, new
MUTANTS = [
    ('the build writer is not emptied', GM,
     '            writer.BaseStream.SetLength(0);\n', ''),
    ('the build writer writes the opcode as 2 bytes', GM,
     '                writer.Write((uint)opCode);\n\n            return writer;', '                writer.Write((ushort)opCode);\n\n            return writer;'),
    ('the build returns the writer\'s whole buffer', GM,
     'var data = ((System.IO.MemoryStream)writer.BaseStream).ToArray();', 'var data = ((System.IO.MemoryStream)writer.BaseStream).GetBuffer();'),
    ('the writer stays in its slot during a build', GM,
     '            buildWriter = null;\n', ''),
    ('DataLength ignores the stream of a built message', GM,
     'return stream != null ? (int)stream.Length : builtData.Length;', 'return builtData != null ? builtData.Length : (int)stream.Length;'),
    ('DataBuffer ignores the stream of a built message', GM,
     'return stream != null ? stream.GetBuffer() : builtData;', 'return builtData ?? stream.GetBuffer();'),
    ('Data of a built message starts at position 0', GM,
     '            stream.Write(builtData, 0, builtData.Length);\n', '            stream.Write(builtData, 0, builtData.Length);\n            stream.Position = 0;\n'),
    ('Data of a built message lacks its last byte', GM,
     'stream.Write(builtData, 0, builtData.Length);', 'stream.Write(builtData, 0, Math.Max(0, builtData.Length - 1));'),
    ('two threads can get two streams', GM,
     'return Interlocked.CompareExchange(ref data, stream, null) ?? stream;', 'data = stream; return stream;'),
    ('the bundle counts a built message as 0 bytes', 'NetworkBundle.cs',
     'CurrentSize += message.DataLength;', 'CurrentSize += message.DataLength == message.DataBuffer.Length ? 0 : message.DataLength;'),
    ('a fragment copies from one byte early', 'MessageFragment.cs',
     'Buffer.BlockCopy(Message.DataBuffer, position, data, 0, dataToSend);', 'Buffer.BlockCopy(Message.DataBuffer, position > 0 ? position - 1 : 0, data, 0, dataToSend);'),
    ('the position update writes the cell before the flags', 'GameMessages/Messages/GameMessageUpdatePosition.cs',
     '            writer.Write((uint)flags);\n            writer.Write(cell);\n', '            writer.Write(cell);\n            writer.Write((uint)flags);\n'),
    ('the motion update makes the movement data after the guid is written', 'GameMessages/Messages/GameMessageUpdateMotion.cs',
     '            writer.Write(wo.Sequences.GetCurrentSequence(SequenceType.ObjectInstance));\n            writer.Write(movementData);',
     '            writer.Write(movementData);\n            writer.Write(wo.Sequences.GetCurrentSequence(SequenceType.ObjectInstance));'),
    ('the sound is sent in the UI queue', 'GameMessages/Messages/GameMessageSound.cs',
     'GameMessageOpcode.Sound, GameMessageGroup.SmartboxQueue, Build', 'GameMessageOpcode.Sound, GameMessageGroup.UIQueue, Build'),
]


def run(cmd, cwd=None, timeout=900):
    # no child's managed heap may pass 3 GB: the same planted fault once took 12 GB in msgrig's race mode
    env = dict(os.environ, MSBUILDDISABLENODEREUSE='1', DOTNET_GCHeapHardLimit='0xC0000000')
    # no child may write a file over 1 GB: a planted fault once made a dump of 15 GB and filled the disk
    limit = lambda: resource.setrlimit(resource.RLIMIT_FSIZE, (1 << 30, 1 << 30))
    p = subprocess.run(cmd, cwd=cwd, env=env, capture_output=True, text=True, timeout=timeout, preexec_fn=limit)
    return p.returncode, p.stdout + p.stderr


def last(out, word):
    lines = [l for l in out.splitlines() if word in l]
    return lines[-1].strip() if lines else ''


def check(bin_dir, tests_dir):
    """Returns a list of (check, caught, note)."""
    results = []
    dump = f'{ROOT}/dumps/mut.dump'
    code, out = run(['dotnet', MSGRIG, bin_dir, DATS, 'dump', dump, '40000', '1'], cwd=CONFIG_DIR)
    same = os.path.exists(dump) and subprocess.run(['cmp', '-s', dump, f'{ROOT}/dumps/base-40k.dump']).returncode == 0
    note = last(out, 'PROBLEM') or last(out, 'xception') or ('dump differs' if not same else '')
    results.append(('msgrig dump', code != 0 or not same, note))

    code, out = run(['dotnet', MSGRIG, bin_dir, DATS, 'race', '100000'], cwd=CONFIG_DIR)
    results.append(('msgrig race', code != 0, last(out, 'race ') or last(out, 'xception')))

    wdump = f'{ROOT}/dumps/wire-mut.dump'
    code, out = run(['dotnet', WIRERIG, bin_dir, wdump, '60', '400', '1'])
    same = os.path.exists(wdump) and subprocess.run(['cmp', '-s', wdump, f'{ROOT}/dumps/wire-base-1.dump']).returncode == 0
    note = last(out, 'FAIL') or last(out, 'xception') or ('dump differs' if not same else '')
    results.append(('wirerig', code != 0 or 'every datagram passed' not in out or not same, note))

    code, out = run(['dotnet', 'test', 'ACE.Server.Tests/ACE.Server.Tests.csproj', '-c', 'Release', '--no-restore', '-v', 'q', '-nologo',
                     '--filter', 'FullyQualifiedName~GameMessageTests'], cwd=tests_dir)
    results.append(('unit tests', 'Passed!' not in out, last(out, 'Failed!') or last(out, 'error')))
    return results


def main():
    names = sys.argv[1:]
    if not os.path.exists(f'{ROOT}/dumps/base-40k.dump'):
        run(['dotnet', MSGRIG, BASE_BIN, DATS, 'dump', f'{ROOT}/dumps/base-40k.dump', '40000', '1'], cwd=CONFIG_DIR)

    if os.path.exists(MUT):
        shutil.rmtree(MUT)
    shutil.copytree(NEW, MUT, symlinks=True)

    print('unchanged (must pass every check):')
    for name, caught, note in check(f'{NEW}/{BIN}', f'{NEW}/Source'):
        print(f'    {name:<12} {"FAILS" if caught else "passes"}  {note[:110]}')
    sys.stdout.flush()

    missed = 0
    for name, file, old, new in MUTANTS:
        if names and name not in names:
            continue
        path = f'{MUT}/{NET}/{file}'
        original = open(f'{NEW}/{NET}/{file}').read()
        assert original.count(old) == 1, (name, original.count(old))
        open(path, 'w').write(original.replace(old, new))
        code, out = run(['dotnet', 'build', 'ACE.Server/ACE.Server.csproj', '-c', 'Release', '-v', 'q', '-nologo'], cwd=f'{MUT}/Source')
        if code != 0:
            print(f'{name}: DOES NOT BUILD\n{out[-600:]}')
        else:
            results = check(f'{MUT}/{BIN}', f'{MUT}/Source')
            by = [n for n, caught, _ in results if caught]
            if not by:
                missed += 1
            print(f'{name}: {"caught by " + ", ".join(by) if by else "NOT CAUGHT"}')
            for n, caught, note in results:
                if caught and note:
                    print(f'    {n:<12} {note[:130]}')
        sys.stdout.flush()
        open(path, 'w').write(original)
    run(['dotnet', 'build-server', 'shutdown'])
    print(f'not caught: {missed}')


main()
