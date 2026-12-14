#!/usr/bin/env python3
"""Plants one fault at a time in a copy of the changed source, builds it, and runs the checks on it.

Checks: physrig move (60 s), transit and transit with players (400 rounds) against the files the unchanged master
build wrote, and the unit tests of the two changed areas.
usage: mutate.py [name ...]   (no names: all of them)
       mutate.py count        (no fault: counts how often find_cell_list's loop runs and takes a cell out)
"""
import os
import resource
import shutil
import subprocess
import sys

ROOT = '/home/user/ace-phys'
BASE = f'{ROOT}/src-base'       # master
NEW = f'{ROOT}/src-new'         # master with the change
MUT = f'{ROOT}/src-mut'
BIN = 'Source/ACE.Server/bin/Release/net10.0'
RIG = f'{ROOT}/physrig/bin/Release/net10.0/physrig.dll'
SPAWNS = f'{ROOT}/physrig/spawns.txt'
DATS = '/home/user/ace-lt/dats/'
OUT = f'{ROOT}/out/mut'
S = 'Source/ACE.Server/Physics/'

M = {
 # P.9
 'mt-fresh-each-use': (S+'Managers/MoveToManager.cs', [('movementParams ??= CreateMotionParams();\n                    _StopMotion(CurrentCommand, movementParams);\n\n                    CurrentCommand = 0;\n                    stop_aux_command(movementParams);', 'movementParams ??= CreateMotionParams();\n                    _StopMotion(CurrentCommand, movementParams);\n\n                    CurrentCommand = 0;\n                    stop_aux_command(CreateMotionParams());')]),
 'mt-no-cancel-flag': (S+'Managers/MoveToManager.cs', [('            movementParams.CancelMoveTo = false;\n\n            movementParams.Speed = MovementParams.Speed;\n            movementParams.HoldKeyToApply = MovementParams.HoldKeyToApply;\n\n            return movementParams;', '            movementParams.Speed = MovementParams.Speed;\n            movementParams.HoldKeyToApply = MovementParams.HoldKeyToApply;\n\n            return movementParams;')]),
 'mt-no-speed': (S+'Managers/MoveToManager.cs', [('            movementParams.Speed = MovementParams.Speed;\n            movementParams.HoldKeyToApply = MovementParams.HoldKeyToApply;\n\n            return movementParams;', '            movementParams.HoldKeyToApply = MovementParams.HoldKeyToApply;\n\n            return movementParams;')]),
 'mt-no-holdkey': (S+'Managers/MoveToManager.cs', [('            movementParams.HoldKeyToApply = MovementParams.HoldKeyToApply;\n\n            return movementParams;', '            return movementParams;')]),
 'mt-skip-stop-animating': (S+'Managers/MoveToManager.cs', [('            else if (AuxCommand != 0)\n                stop_aux_command(movementParams ??= CreateMotionParams());\n\n            var dist', '            var dist')]),
 'mt-skip-stop-turned': (S+'Managers/MoveToManager.cs', [('                    PhysicsObj.set_heading(heading, true);\n\n                    stop_aux_command(movementParams ??= CreateMotionParams());', '                    PhysicsObj.set_heading(heading, true);')]),
 'mt-skip-set-heading': (S+'Managers/MoveToManager.cs', [('                    PhysicsObj.set_heading(heading, true);\n\n                    stop_aux_command(movementParams ??= CreateMotionParams());', '                    stop_aux_command(movementParams ??= CreateMotionParams());')]),
 'mt-always-set-heading': (S+'Managers/MoveToManager.cs', [('                else if (AuxCommand != 0)\n                {\n                    // custom: sync for server ticrate\n                    PhysicsObj.set_heading(heading, true);', '                else\n                {\n                    // custom: sync for server ticrate\n                    PhysicsObj.set_heading(heading, true);')]),
 # P.10
 'cl-no-removal': (S+'Common/ObjCell.cs', [('                    foreach (var cell in hiddenCells)\n                        cellArray.remove_cell(cell);', '                    foreach (var cell in hiddenCells)\n                        GC.KeepAlive(cell);')]),
 'cl-remove-first-only': (S+'Common/ObjCell.cs', [('                    foreach (var cell in hiddenCells)\n                        cellArray.remove_cell(cell);', '                    cellArray.remove_cell(hiddenCells[0]);')]),
 'cl-remove-found': (S+'Common/ObjCell.cs', [('                    if (!found)\n                    {\n                        hiddenCells ??=', '                    if (found)\n                    {\n                        hiddenCells ??=')]),
 # S.7
 'tm-receiver-no-copy': (S+'Managers/TargetManager.cs', [('TargetInfo = new TargetInfo(update);    // ref?', 'TargetInfo = update;')]),
 'tm-last-sent-alias': (S+'Managers/TargetManager.cs', [('            if (voyeur.LastSentPosition == null)\n                voyeur.LastSentPosition = new Position(pos);', '            if (voyeur.LastSentPosition == null)\n                voyeur.LastSentPosition = pos;')]),
 'tm-last-sent-cell-only': (S+'Managers/TargetManager.cs', [('                voyeur.LastSentPosition.Frame = pos.Frame;\n', '')]),
 'tm-last-sent-frame-only': (S+'Managers/TargetManager.cs', [('                voyeur.LastSentPosition.ObjCellID = pos.ObjCellID;\n', '')]),
 'tm-last-sent-never-again': (S+'Managers/TargetManager.cs', [('            else\n            {\n                voyeur.LastSentPosition.ObjCellID = pos.ObjCellID;\n                voyeur.LastSentPosition.Frame = pos.Frame;\n            }\n', '')]),
 'tm-interp-is-own-position': (S+'Managers/TargetManager.cs', [('info.InterpolatedPosition = pos;', 'info.InterpolatedPosition = PhysicsObj.Position;')]),
 'tm-no-handle-update': (S+'Managers/TargetManager.cs', [('            PhysicsObj.HandleUpdateTarget(TargetInfo);\n\n            if (update.Status', '            if (update.Status')]),
 # PC.6
 'co-no-touch-time': (S+'PhysicsObj.cs', [('                record.TouchedTime = PhysicsTimer.CurrentTime;\n', '')]),
 'co-no-ethereal': (S+'PhysicsObj.cs', [('                record.Ethereal = ethereal;\n', '                record.Ethereal = !ethereal;\n')]),
 'co-never-new': (S+'PhysicsObj.cs', [('                CollisionTable.Add(obj.ID, new CollisionRecord(PhysicsTimer.CurrentTime, ethereal));', '                GC.KeepAlive(obj);')]),
 # S.8
 'ce-never-ends': (S+'PhysicsObj.cs', [('                    ends ??= new List<uint>();\n                    ends.Add(collision_id);', '                    GC.KeepAlive(kvp);')]),
 'ce-ends-first-only': (S+'PhysicsObj.cs', [('                    ends ??= new List<uint>();\n                    ends.Add(collision_id);', '                    if (ends == null) { ends = new List<uint>(); ends.Add(collision_id); }')]),
 'ce-no-end-report': (S+'PhysicsObj.cs', [('                CollisionTable.Remove(end);\n                report_object_collision_end(end);', '                CollisionTable.Remove(end);')]),
}
COUNT = (S+'Common/ObjCell.cs', [('                List<ObjCell> hiddenCells = null;\n', '                List<ObjCell> hiddenCells = null;\n                DbgLoops++; DbgCells += cellArray.Cells.Count;\n'), ('                if (hiddenCells != null)\n                {', '                if (hiddenCells != null)\n                {\n                    DbgRemovals++;'), ('        public static void find_cell_list(Position position, int numSphere, List<Sphere> sphere, CellArray cellArray, ref ObjCell currCell, SpherePath path)\n', '        public static long DbgLoops, DbgCells, DbgRemovals, DbgCalls;\n        public static void find_cell_list(Position position, int numSphere, List<Sphere> sphere, CellArray cellArray, ref ObjCell currCell, SpherePath path)\n'), ('            cellArray.NumCells = 0;\n            cellArray.AddedOutside = false;\n\n            var visibleCell = GetVisible(position.ObjCellID);\n\n            if ((position.ObjCellID & 0xFFFF) >= 0x100)\n            {\n                if (path != null)\n                    path.HitsInteriorCell = true;', '            DbgCalls++;\n            cellArray.NumCells = 0;\n            cellArray.AddedOutside = false;\n\n            var visibleCell = GetVisible(position.ObjCellID);\n\n            if ((position.ObjCellID & 0xFFFF) >= 0x100)\n            {\n                if (path != null)\n                    path.HitsInteriorCell = true;')])


def run(cmd, cwd=None, timeout=900, extra=None):
    # no child's managed heap may pass 3 GB and no child may write a file over 1 GB (see net-msg: a planted fault
    # once wrote a 15 GB dump)
    env = dict(os.environ, MSBUILDDISABLENODEREUSE='1', DOTNET_GCHeapHardLimit='0xC0000000', **(extra or {}))
    limit = lambda: resource.setrlimit(resource.RLIMIT_FSIZE, (1 << 30, 1 << 30))
    try:
        p = subprocess.run(cmd, cwd=cwd, env=env, capture_output=True, text=True, timeout=timeout, preexec_fn=limit)
    except subprocess.TimeoutExpired:
        return 1, 'timed out'
    return p.returncode, p.stdout + p.stderr


def last(out, word):
    lines = [l for l in out.splitlines() if word in l]
    return lines[-1].strip() if lines else ''


RIGS = [('rig move', ['move', DATS, SPAWNS, None, '60'], None),
        ('rig transit', ['transit', DATS, SPAWNS, None, '400'], None),
        ('rig transit, players', ['transit', DATS, SPAWNS, None, '400'], {'RIG_PLAYERS': '8'})]


def rigs(bin_dir, tag):
    """Runs the three rig checks; returns [(check, out file, console output)]."""
    done = []
    for i, (name, args, extra) in enumerate(RIGS):
        out_file = f'{OUT}/{tag}-{i}.txt'
        if os.path.exists(out_file):
            os.remove(out_file)
        code, out = run(['dotnet', RIG, bin_dir] + [out_file if a is None else a for a in args], cwd=OUT, extra=extra)
        done.append((name, out_file, out))
    return done


def check(bin_dir, tests_dir):
    """Returns a list of (check, caught, note)."""
    results = []
    for i, (name, out_file, out) in enumerate(rigs(bin_dir, 'mut')):
        same = os.path.exists(out_file) and subprocess.run(['cmp', '-s', out_file, f'{OUT}/ref-{i}.txt']).returncode == 0
        threw = last(out, ' threw')
        note = last(out, 'xception') or ('' if same else 'file differs' + ('' if ', 0 threw' in threw else '; ' + threw[-60:]))
        results.append((name, not same, note))
    code, out = run(['dotnet', 'test', 'ACE.Server.Tests/ACE.Server.Tests.csproj', '-c', 'Release', '-v', 'q', '-nologo',
                     '--filter', 'FullyQualifiedName~CollisionTableTests|FullyQualifiedName~TargetManagerTests'], cwd=tests_dir)
    results.append(('unit tests', 'Passed!' not in out, last(out, 'Failed!') or last(out, 'error')))
    return results


def plant(file, edits):
    data = open(f'{NEW}/{file}', 'rb').read().decode('utf-8')
    text = data.replace('\r\n', '\n')
    for old, new in edits:
        assert text.count(old) == 1, (text.count(old), old[:60])
        text = text.replace(old, new)
    open(f'{MUT}/{file}', 'wb').write(text.replace('\n', '\r\n').encode('utf-8'))


def build():
    return run(['dotnet', 'build', 'ACE.Server/ACE.Server.csproj', '-c', 'Release', '-v', 'q', '-nologo'], cwd=f'{MUT}/Source')


def main():
    names = sys.argv[1:]
    os.makedirs(OUT, exist_ok=True)
    if os.path.exists(MUT):
        shutil.rmtree(MUT)
    shutil.copytree(NEW, MUT, symlinks=True)

    if names == ['count']:
        plant(*COUNT)
        code, out = build()
        if code != 0:
            print(f'count: DOES NOT BUILD\n{out[-600:]}')
        for name, _, out in rigs(f'{MUT}/{BIN}', 'count'):
            print(f'{name}:')
            for line in out.splitlines():
                if 'find_cell_list' in line or 'hidden neighbour' in line:
                    print(f'    {line.strip()}')
        shutil.copyfile(f'{NEW}/{COUNT[0]}', f'{MUT}/{COUNT[0]}')
        build()
        run(['dotnet', 'build-server', 'shutdown'])
        return

    rigs(f'{BASE}/{BIN}', 'ref')
    print('unchanged (must pass every check):')
    for name, caught, note in check(f'{NEW}/{BIN}', f'{NEW}/Source'):
        print(f'    {name:<21} {"FAILS" if caught else "passes"}  {note[:110]}')
    sys.stdout.flush()

    missed = 0
    for name, (file, edits) in M.items():
        if names and name not in names:
            continue
        plant(file, edits)
        code, out = build()
        if code != 0:
            print(f'{name}: DOES NOT BUILD\n{out[-600:]}')
        else:
            results = check(f'{MUT}/{BIN}', f'{MUT}/Source')
            by = [n for n, caught, _ in results if caught]
            if not by:
                missed += 1
            print(f'{name}: {"caught by " + "; ".join(by) if by else "NOT CAUGHT"}')
            for n, caught, note in results:
                if caught and note and note != 'file differs':
                    print(f'    {n:<21} {note[:130]}')
        sys.stdout.flush()
        shutil.copyfile(f'{NEW}/{file}', f'{MUT}/{file}')
    run(['dotnet', 'build-server', 'shutdown'])
    print(f'not caught: {missed}')


main()
