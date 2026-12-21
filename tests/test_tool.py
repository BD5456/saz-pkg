# SPDX-License-Identifier: MIT
"""CLI integration and adversarial archive tests; generates only original synthetic data.

Usage: python -B tests/test_tool.py --exe ABSOLUTE_PATH_TO_EXE
No recursive deletion: each run leaves a small, isolated research/test-runs/<uuid> directory.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import random
import struct
import subprocess
import sys
import time
import uuid
import zlib
from reference_codec import Asset, package_bytes

parser = argparse.ArgumentParser()
parser.add_argument('--exe', type=Path, required=True)
parser.add_argument('--work-root', type=Path)
args = parser.parse_args()
EXE = args.exe.resolve(strict=True)
WORK = ((args.work_root or Path(__file__).resolve().parents[1] / 'research' / 'test-runs') / uuid.uuid4().hex).resolve()
WORK.mkdir(parents=True)
RESULTS = []
START = time.monotonic()

class Skipped(Exception):
    pass

def case(name, function):
    before = time.monotonic()
    try:
        function()
        row = dict(name=name, status='passed')
    except Skipped as e:
        row = dict(name=name, status='skipped', detail=str(e))
    except Exception as e:
        row = dict(name=name, status='failed', detail=repr(e))
    row['seconds'] = time.monotonic() - before
    RESULTS.append(row)
    print(row['status'].upper(), name, row.get('detail', ''), flush=True)

def fixture(label, assets, *, basename=None, **kwargs):
    directory = WORK / label
    source = directory / 'source'
    source.mkdir(parents=True, exist_ok=True)
    pkg = source / (basename or (label + '.pkg'))
    data, meta = package_bytes(pkg.name, assets, **kwargs)
    pkg.write_bytes(data)
    return pkg, directory / 'output', meta

def run(*argv, code=0, timeout=45):
    proc = subprocess.run([str(EXE), *(str(a) for a in argv)], input='', capture_output=True, encoding='utf-8', errors='replace', timeout=timeout)
    assert proc.returncode == code, (proc.returncode, code, proc.stdout[-4000:], proc.stderr[-4000:])
    return proc

def report(*argv, code=0):
    return json.loads(run(*argv, '--json', '--quiet', code=code).stdout)

def reject(label, assets=None, *, command='extract', mutate=None, expected=None, **kwargs):
    p, out, meta = fixture(label, assets if assets is not None else [Asset('folder/file.bin', b'example data', 6)], **kwargs)
    if mutate:
        p.write_bytes(mutate(bytearray(p.read_bytes()), meta))
    original = hashlib.sha256(p.read_bytes()).digest()
    command_args = [command, p] + (['--out', out] if command == 'extract' else [])
    r = run(*command_args, code=1)
    if expected:
        assert expected.lower() in (r.stdout + r.stderr).lower(), (expected, r.stdout, r.stderr)
    assert hashlib.sha256(p.read_bytes()).digest() == original
    if out.exists():
        assert not list(out.rglob('*.tmp')), 'unverified temporary file remained'
        assert not [x for x in out.rglob('*') if x.is_file()], 'unverified output was published'
    return p, out

def matrix():
    rng = random.Random(77)
    lengths = (0, 1, 2, 3, 4, 5, 63, 64, 65, 1023, 1024, 1025, 65535, 65536, 65537)
    assets = [Asset(f'f{f}/Mixed_CASE_素材_{i}.bin', rng.randbytes(n), f) for f in range(8) for i, n in enumerate(lengths)]
    assets += [Asset('短.dat', b'odd name' * 199, 6), Asset('a\\b\\c.txt', b'backslash key semantics', 7), Asset('empty-zlib.bin', b'', 7, payload_override=zlib.compress(b''))]
    p, out, meta = fixture('roundtrip_matrix', assets, basename='Matrix_数据.PKG')
    r = report('list', p)
    assert r['entry_count'] == len(assets)
    assert [e['name'] for e in r['packages'][0]['entries']] == [a.name for a in assets]
    assert [e['data_offset'] for e in r['packages'][0]['entries']] == [meta['data_base']+e['page']*1024 for e in meta['entries']]
    result = report('extract', p, '--out', out)
    assert result['payload_md5_verified'] == len(assets) == result['extracted']
    for a in assets:
        assert (out / a.name.replace('\\', '/')).read_bytes() == a.data, a.name
    r = report('extract', p, '--out', out, '--resume')
    assert r['existing_files_verified'] == len(assets) and r['payload_md5_verified'] == 0
    v = report('verify', p)
    assert v['payload_md5_verified'] == len(assets)
case('roundtrip flags 0..7, empty, Unicode/case, word/header/buffer boundaries, resume', matrix)

def padding_masks():
    for byte in (0, 1, 126, 127, 128, 129, 254, 255):
        p, _, _ = fixture(f'padding_{byte}', [Asset('a.bin', b'data')], first_byte=byte)
        assert report('verify', p)['payload_md5_verified'] == 1
case('signed padding byte positive/negative extremes', padding_masks)

def large_index():
    assets = [Asset(f'sub/entry_{i:05d}_x.bin', b'' if i % 2 else struct.pack('<I', i), 6) for i in range(3001)]
    p, _, meta = fixture('large_index', assets)
    assert meta['index_bytes'] > 3 * 65536
    assert report('verify', p)['payload_md5_verified'] == len(assets)
case('multi-buffer index and repeated empty payload offsets', large_index)

case('reject unsupported version 4', lambda: reject('version4', version=4, expected='version 4'))
case('reject unsupported version 2', lambda: reject('version2', version=2, expected='version 2'))
case('reject header checksum corruption', lambda: reject('header_bad', bad_header=True))
case('reject excessive entry count', lambda: reject('count_bad', count_override=0x7fffffff))
case('reject index checksum corruption', lambda: reject('index_bad', [Asset('x.bin', b'data', bad_checksum=True)]))
case('reject excessive name length', lambda: reject('name_length_bad', [Asset('x.bin', b'data', name_length_override=0x7fffffff)]))
case('reject excessive digest count', lambda: reject('digest_count_bad', [Asset('x.bin', b'data', digest_count_override=0x10001)]))
case('reject invalid UTF16 filename', lambda: reject('invalid_utf16', [Asset('bad\ud800.bin', b'data')]))
case('reject truncated initial header', lambda: reject('truncated_header', mutate=lambda b, m: b[:12]))
case('reject truncated index', lambda: reject('truncated_index', mutate=lambda b, m: b[:m['index_start']+9]))
case('reject out-of-range payload page', lambda: reject('page_bad', [Asset('x.bin', b'data', page_override=0xffffffff)]))
case('reject overlapping payload pages', lambda: reject('overlap', [Asset('x.bin', b'data'), Asset('y.bin', b'other', page_override=0)]))
case('reject unknown encryption flag', lambda: reject('flag_unknown', [Asset('x.bin', b'data', flags=14)]))
case('reject unverified hash-key mode', lambda: reject('flag_hashkey', [Asset('x.bin', b'data', flags=38)]))
case('reject optional-metadata payload mode', lambda: reject('flag_extra', [Asset('x.bin', b'data', flags=22)]))
case('reject chunk encryption', lambda: reject('chunk_mode', [Asset('x.bin', b'data', flags=6, chunk=1024, digests=bytes(16))]))
case('reject incorrect plaintext MD5, remove temp', lambda: reject('bad_md5', [Asset('x.bin', b'data', flags=6, declared_md5=bytes(16))]))
case('reject empty-resource MD5', lambda: reject('bad_empty_md5', [Asset('empty.bin', b'', declared_md5=bytes(16))]))
case('reject zero stored bytes for nonempty resource', lambda: reject('bad_zero_stored', [Asset('x.bin', b'data', payload_override=b'')]))
case('reject excessive uncompressed stored size', lambda: reject('stored_mismatch', [Asset('x.bin', b'data', flags=6, declared_size=0)]))
case('reject decompressed size overrun', lambda: reject('size_small', [Asset('x.bin', b'content'*20000, declared_size=1)]))
case('reject decompressed size underrun', lambda: reject('size_large', [Asset('x.bin', b'content', declared_size=4096)]))
case('reject missing zlib trailer', lambda: reject('zlib_no_trailer', [Asset('x.bin', b'abcd'*3000, payload_override=zlib.compress(b'abcd'*3000)[:-4])]))
case('reject corrupt zlib trailer', lambda: reject('zlib_bad_trailer', [Asset('x.bin', b'abcd'*3000, payload_override=zlib.compress(b'abcd'*3000)[:-1]+b'\xff')]))
case('reject excessive zlib trailing bytes', lambda: reject('zlib_extra', [Asset('x.bin', b'data', payload_override=zlib.compress(b'data')+bytes(16))]))

unsafe = ('../escape.bin', 'a/../../escape.bin', '/absolute.bin', r'C:\escape.bin', r'\\server\share\escape.bin',
          'a:ads', 'a/b:ads', 'a/./b', 'a//b', 'a/../b', 'NUL', 'CON.txt', 'com1.bin', 'LPT9', 'COM¹.dat',
          'conin$', 'CONOUT$.bin', 'name.', 'name ', 'a\x00b', 'a\nb', 'a?b', 'a*b', 'a|b', 'a<b', 'a"b')
for i, unsafe_name in enumerate(unsafe):
    case('reject unsafe path ' + repr(unsafe_name), lambda i=i, n=unsafe_name: reject(f'unsafe_{i}', [Asset(n, b'outside? no')]))
case('reject case-insensitive name collision', lambda: reject('case_collision', [Asset('A/file.bin', b'one'), Asset('a/File.bin', b'two')]))
case('reject duplicate exact index name', lambda: reject('exact_collision', [Asset('x.bin', b'one'), Asset('x.bin', b'two')]))
case('reject file/directory output collision', lambda: reject('directory_collision', [Asset('a', b'one'), Asset('a/b', b'two')]))

def rename_bad():
    p, _, _ = fixture('renamed', [Asset('file.bin', b'test')])
    renamed = p.with_name('unrelated-name.pkg')
    renamed.write_bytes(p.read_bytes())
    run('verify', renamed, code=1)
case('original package basename is required', rename_bad)

def placeholder():
    p = WORK / 'empty_placeholder.pkg'; p.write_bytes(b'')
    r = report('verify', p)
    assert r['archive_count'] == 0 and r['placeholder_count'] == 1 and r['payload_md5_verified'] == 0
case('zero-byte package is a labeled placeholder, not a verified archive', placeholder)

def no_matches():
    p, out, _ = fixture('no_match', [Asset('a.txt', b'x')])
    run('extract', p, '--out', out, '--include', '*.ltb', code=1)
    assert not out.exists()
case('unmatched extraction filters fail explicitly', no_matches)

def filters():
    assets = [Asset('A/file.LTB', b'model'), Asset('a/file.dtx', b'texture'), Asset('a/no.ltb', b'exclude')]
    p, out, _ = fixture('filters', assets)
    r = report('extract', p, '--out', out, '--include', '*.ltb', '--exclude', '*no.*')
    assert r['selected_count'] == r['extracted'] == 1 and (out/'A/file.LTB').read_bytes() == b'model'
    assert not (out/'a/file.dtx').exists()
case('case-insensitive include/exclude with original output casing', filters)

def no_overwrite():
    p, out, _ = fixture('no_overwrite', [Asset('data.bin', b'original')])
    run('extract', p, '--out', out, '--quiet')
    run('extract', p, '--out', out, '--quiet', code=1)
    assert (out/'data.bin').read_bytes() == b'original'
    (out/'data.bin').write_bytes(b'modified')
    run('extract', p, '--out', out, '--resume', '--quiet', code=1)
    assert (out/'data.bin').read_bytes() == b'modified'
case('never overwrite; resume refuses a different existing hash', no_overwrite)

def source_guard():
    p, _, _ = fixture('source_guard', [Asset('file.bin', b'data')])
    run('extract', p, '--out', p.parent/'new-directory', code=1)
    run('verify', p, '--report', p.parent/'report.json', code=1)
    assert not (p.parent/'new-directory').exists() and not (p.parent/'report.json').exists()
case('output and report may not modify source directories', source_guard)

def reports():
    p, out, _ = fixture('reports', [Asset('file.bin', b'data')])
    rep = p.parent.parent / 'report.json'
    run('extract', p, '--out', out, '--report', rep, '--hash-packages')
    r = json.loads(rep.read_text(encoding='utf8'))
    assert r['success'] and r['extracted'] == 1
    assert r['packages'][0]['sha256'] == hashlib.sha256(p.read_bytes()).hexdigest()
    original = rep.read_bytes()
    run('verify', p, '--report', rep, code=1)
    assert rep.read_bytes() == original
case('atomic JSON reports and no report overwrite', reports)

def report_collision():
    p, out, _ = fixture('report_collision', [Asset('report.json', b'file')])
    run('extract', p, '--out', out, '--report', out/'report.json', code=1)
    assert not out.exists()
case('reject report/resource filename collision', report_collision)

def cross_packages():
    root = WORK/'multiple'; source = root/'source'; source.mkdir(parents=True)
    for name in ('one.pkg', 'two.pkg'):
        (source/name).write_bytes(package_bytes(name, [Asset('same.bin', name.encode())])[0])
    run('extract', source, '--out', root/'merged', code=1)
    r = report('extract', source, '--out', root/'separate', '--per-package')
    assert r['extracted'] == 2
    assert (root/'separate/one/same.bin').read_bytes() == b'one.pkg'
    assert (root/'separate/two/same.bin').read_bytes() == b'two.pkg'
case('cross-package collision refusal and per-package layout', cross_packages)

def limits():
    p, out, _ = fixture('file_limit', [Asset('large.bin', bytes(2*1024*1024))])
    run('extract', p, '--out', out, '--max-file-mib', 1, code=1)
    p, out, _ = fixture('total_limit', [Asset('one.bin', b'data', declared_size=1024*1024*1024), Asset('two.bin', b'data', declared_size=1024*1024*1024)])
    run('verify', p, '--max-total-gib', 1, code=1)
case('per-file and total decompression budgets', limits)

def recurse():
    p, _, _ = fixture('recursive', [Asset('file.bin', b'data')])
    child = p.parent/'child'; child.mkdir()
    name = 'child.pkg'; (child/name).write_bytes(package_bytes(name, [Asset('child.bin', b'child')])[0])
    assert report('verify', p.parent)['payload_md5_verified'] == 1
    assert report('verify', p.parent, '--recursive')['payload_md5_verified'] == 2
case('explicit recursive package discovery', recurse)

def links(kind):
    p, out, _ = fixture('link_' + kind, [Asset('sub/file.bin' if kind=='ancestor' else 'file.bin', b'safe')])
    external = p.parent.parent/'external'; external.mkdir()
    if kind == 'root':
        link, dest = out, external
    elif kind == 'ancestor':
        out.mkdir(); link, dest = out/'sub', external
    elif kind == 'leaf':
        out.mkdir(); dest = external/'untouched.bin'; dest.write_bytes(b'unchanged'); link = out/'file.bin'
    else:
        link = p.parent/'alias.pkg'; dest = p
    try:
        os.symlink(dest, link, target_is_directory=kind in ('root', 'ancestor'))
    except OSError as ex:
        if kind not in ('root', 'ancestor'):
            raise Skipped('OS did not grant creation of a test file symlink: '+str(ex))
        # Directory junctions need no symlink privilege. Scope both paths to this synthetic run.
        assert link.absolute().is_relative_to(WORK) and dest.resolve().is_relative_to(WORK)
        env = os.environ.copy(); env['SAZ_TEST_LINK'] = str(link); env['SAZ_TEST_DEST'] = str(dest)
        made = subprocess.run(['powershell.exe', '-NoProfile', '-Command',
            'New-Item -ItemType Junction -Path $env:SAZ_TEST_LINK -Target $env:SAZ_TEST_DEST -ErrorAction Stop | Out-Null'],
            env=env, capture_output=True, timeout=15)
        assert made.returncode == 0, made.stderr
    if kind == 'source':
        run('verify', link, code=1)
    else:
        run('extract', p, '--out', out, code=1)
        if kind=='leaf': assert dest.read_bytes() == b'unchanged'
        else: assert not list(external.iterdir())
for kind in ('root', 'ancestor', 'leaf', 'source'):
    case('reject reparse/symlink ' + kind, lambda k=kind: links(k))

def race_no_overwrite():
    asset = Asset('large.bin', b'A' * (64*1024*1024))
    p, out, _ = fixture('race_no_overwrite', [asset])
    proc = subprocess.Popen([str(EXE), 'extract', str(p), '--out', str(out), '--quiet'], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    found = False
    deadline = time.monotonic()+15
    while proc.poll() is None and time.monotonic() < deadline:
        if out.exists() and list(out.glob('.sazpkg-*.tmp')):
            with (out/'large.bin').open('xb') as f: f.write(b'concurrent user file')
            found = True; break
        time.sleep(0.001)
    stdout, stderr = proc.communicate(timeout=30)
    if not found:
        raise Skipped('Race window not observed; regular no-overwrite tests still ran.')
    assert proc.returncode == 1, (proc.returncode, stdout, stderr)
    assert (out/'large.bin').read_bytes() == b'concurrent user file'
    assert not list(out.glob('.sazpkg-*.tmp'))
case('atomic commit refuses a destination created during decoding', race_no_overwrite)

def locked_parent():
    asset = Asset('locked/large.bin', b'B' * (64*1024*1024))
    p, out, _ = fixture('race_parent_lock', [asset])
    proc = subprocess.Popen([str(EXE), 'extract', str(p), '--out', str(out), '--quiet'], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    found = False
    deadline = time.monotonic()+15
    while proc.poll() is None and time.monotonic() < deadline:
        parent = out/'locked'
        if parent.exists() and list(parent.glob('.sazpkg-*.tmp')):
            # Both exact move paths are verified inside this run's isolated test directory.
            target = out/'moved'
            assert parent.resolve().is_relative_to(WORK) and target.absolute().is_relative_to(WORK)
            try: parent.rename(target)
            except PermissionError: found = True
            else: raise AssertionError('Writer allowed replacing its active output parent')
            break
        time.sleep(0.001)
    stdout, stderr = proc.communicate(timeout=30)
    if not found: raise Skipped('Directory-lock race window not observed.')
    assert proc.returncode == 0, (proc.returncode, stdout, stderr)
    assert hashlib.md5((out/'locked/large.bin').read_bytes()).digest() == hashlib.md5(asset.data).digest()
case('output parent cannot be renamed while a file is being decoded', locked_parent)


def parent_source_guard():
    p, _, _ = fixture('source_parent_guard', [Asset('source/new.bin', b'data')])
    run('extract', p, '--out', p.parent.parent, code=1)
    assert not (p.parent/'new.bin').exists()
case('output cannot contain the source tree either', parent_source_guard)

def report_tree_collision():
    for i, (resource, report_relative) in enumerate((('a', 'a/report.json'), ('a/b', 'a'))):
        p, out, _ = fixture('report_tree_' + str(i), [Asset(resource, b'data')])
        run('extract', p, '--out', out, '--report', out/report_relative, code=1)
        assert not out.exists()
case('reject report/resource ancestor and descendant collisions', report_tree_collision)

def mutation_fuzz():
    assets = [Asset('a.bin', bytes(range(256))*5), Asset('b.mtr', b'Material'*399, 6), Asset('c.bin', b'')]
    base, meta = package_bytes('mutant.pkg', assets)
    rng = random.Random(0x20261011)
    for i in range(64):
        source = WORK/'mutations'/str(i); source.mkdir(parents=True)
        p = source/'mutant.pkg'; data = bytearray(base)
        if i < 32:
            del data[rng.randrange(1, len(data)):]
        else:
            for _ in range(1+i%3): data[rng.randrange(len(data))] ^= rng.randrange(1, 256)
        p.write_bytes(data)
        before = hashlib.sha256(data).digest()
        proc = subprocess.run([str(EXE), 'verify', str(p), '--quiet'], input='', capture_output=True, timeout=10)
        assert proc.returncode in (0,1), (i, proc.returncode, proc.stderr)
        assert hashlib.sha256(p.read_bytes()).digest() == before
case('64 deterministic truncation/bitflip mutations terminate without writes or crashes', mutation_fuzz)

summary = dict(tool_sha256=hashlib.sha256(EXE.read_bytes()).hexdigest(), executable=str(EXE), workspace=str(WORK),
               passed=sum(r['status']=='passed' for r in RESULTS), failed=sum(r['status']=='failed' for r in RESULTS),
               skipped=sum(r['status']=='skipped' for r in RESULTS), seconds=time.monotonic()-START, cases=RESULTS)
(WORK/'results.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding='utf8')
print(json.dumps({k:v for k,v in summary.items() if k!='cases'}, ensure_ascii=False, indent=2))
sys.exit(1 if summary['failed'] else 0)
