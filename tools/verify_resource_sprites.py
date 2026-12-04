"""Compare multi-Sprite resource lookups in a built desktop player with the supplied SDEZ release."""
import argparse
from collections import defaultdict
import os
from pathlib import Path
import struct

import UnityPy


def sprite_paths(root):
    env = UnityPy.load(str(root / 'globalgamemanagers'), *map(str, root.glob('*.assets')))
    manager, = (obj.read() for obj in env.objects if obj.type.name == 'ResourceManager')
    paths = defaultdict(list)
    for key, pointer in manager.m_Container:
        if not pointer.m_PathID or (obj := pointer.deref()).type.name != 'Sprite':
            continue
        # Both supported versions serialize the same prefix. Reading only this prefix
        # also works for Unity 6 player files built without embedded type trees.
        raw = obj.get_raw_data()
        name_size, = struct.unpack_from('<I', raw)
        offset = (4 + name_size + 3) & ~3
        rect_offset_border_ppu_pivot = struct.unpack_from('<13f', raw, offset)
        paths[key].append((obj.peek_name(), *rect_offset_border_ppu_pivot))
    return paths


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, default=os.getenv('MAIMAI_DATA_ROOT'))
    parser.add_argument('--player-data', type=Path, required=True, help='Built player directory containing globalgamemanagers')
    args = parser.parse_args()
    if not args.source:
        parser.error('Pass --source Sinmai_Data or set MAIMAI_DATA_ROOT to StreamingAssets')
    source = args.source.parent if args.source.name == 'StreamingAssets' else args.source
    for path in (source, args.player_data):
        if not (path / 'globalgamemanagers').is_file():
            parser.error(f'Missing globalgamemanagers in {path}')
    expected = {k: v for k, v in sprite_paths(source).items() if len(v) > 1}
    if not expected:
        raise SystemExit('No multi-Sprite resource paths in the supplied source')
    actual = sprite_paths(args.player_data)
    different = [k for k, v in expected.items() if actual.get(k) != v]
    print(f'{len(expected)} source multi-Sprite paths, {sum(map(len, expected.values()))} sprites, {len(different)} mismatches')
    if different:
        raise SystemExit('\n'.join(different))


if __name__ == '__main__':
    main()
