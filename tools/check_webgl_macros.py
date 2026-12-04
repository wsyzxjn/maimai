"""Compile the game's WebGL C# branches against a locally built Player's managed references."""
import argparse
from pathlib import Path
import subprocess
import tempfile

from unity_editor import default_editor


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--unity', type=Path, default=default_editor(), help='Path to the macOS Unity editor executable')
    args = parser.parse_args()
    if not args.unity.is_file():
        parser.error("Install Unity 6000.6.0f1 and set UNITY_EDITOR or pass --unity")
    sdk = args.unity.resolve().parents[1] / 'Resources/Scripting/DotNetSdk'
    compiler, = sdk.glob('sdk/*/Roslyn/bincore/csc.dll')
    candidates = Path('Library/Bee/artifacts').glob('*P.dag/Assembly-CSharp.rsp')
    desktop = [path for path in candidates if '-define:UNITY_STANDALONE' in path.read_text()]
    if not desktop:
        parser.error('Build a desktop player first')
    rsp = max(desktop, key=lambda path: path.stat().st_mtime)
    lines = rsp.read_text().splitlines()
    with tempfile.TemporaryDirectory() as tmp:
        target = Path(tmp) / 'webgl.rsp'
        lines = [line for line in lines if not line.startswith(('-out:', '-refout:', '-define:PLATFORM_', '-define:UNITY_STANDALONE', '-define:ENABLE_MONO'))]
        lines.extend(['-define:UNITY_WEBGL', '-define:PLATFORM_WEBGL', '-define:ENABLE_IL2CPP', f'-out:"{tmp}/Assembly-CSharp.dll"'])
        target.write_text('\n'.join(lines) + '\n')
        print(f'Checking {rsp} with UNITY_WEBGL, PLATFORM_WEBGL, ENABLE_IL2CPP', flush=True)
        subprocess.run([sdk / 'dotnet', compiler, '@' + str(target)], check=True)
        print('WebGL managed macro compilation passed (no IL2CPP link or browser run).')


if __name__ == '__main__':
    main()
