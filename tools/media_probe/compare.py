"""Compare the desktop decoder to the existing content server's unlooped vgmstream reference.

Build Probe.csproj first. Run in the content_server's existing Python environment with NumPy.
Outputs stay in the supplied evidence directory. No server is started.
"""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import wave

import numpy as np

repo = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(repo))
from tools.content_server.media import cue_bank, module


def compare(source, extractor, probe, output):
    banks = {'music000125': (0, 1), 'Mai2Cue': (62, 129), 'Voice_000001': (0,), 'KALEID_MV_MAS': (0,)}
    for bank, ids in banks.items():
        acb = source / (bank + '.acb')
        awb = acb.with_suffix('.awb')
        awb = awb if awb.is_file() else None
        reference = cue_bank(extractor, acb, awb, output)
        for cue_id in ids:
            cue = reference[str(cue_id)]
            stem = output / f'{bank}-{cue_id}'
            raw, wav = stem.with_suffix('.pcm'), stem.with_suffix('.wav')
            result = subprocess.check_output(['dotnet', probe, 'audio', acb, awb or '-', str(cue_id), raw], text=True)
            actual = json.loads(result)
            subprocess.run(['vgmstream-cli', '-i', '-s', str(cue['streamIndex']), '-o', wav,
                            awb if cue['source'] == 'awb' else acb], check=True, stdout=subprocess.DEVNULL)
            with wave.open(str(wav)) as f:
                rate, channels = f.getframerate(), f.getnchannels()
                assert f.getsampwidth() == 2 and (rate, channels) == (actual['Rate'], actual['Channels'])
                begin = round(cue['previewStartMs'] * rate / 1000)
                end = round(cue['previewEndMs'] * rate / 1000) or f.getnframes()
                assert end - begin == actual['Frames']
                f.setpos(begin)
                x = np.frombuffer(f.readframes(end - begin), '<i2').astype(np.float64)
            y = np.fromfile(raw, '<i2').astype(np.float64)
            assert x.size == y.size == (end - begin) * channels
            error = x - y
            corr = float(np.corrcoef(x, y)[0, 1])
            print(json.dumps(dict(bank=bank, cue=cue_id, rate=rate, channels=channels, frames=end-begin,
                                  correlation=corr, rmse=float(np.sqrt(np.mean(error**2))),
                                  peakError=float(np.max(np.abs(error))))), flush=True)
            if not corr > .999:
                raise ValueError(f'Waveform mismatch for {bank}/{cue_id}')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('sound_data', type=Path)
    parser.add_argument('extractor', type=Path, help='tools/asset_pipeline/sdez-extractor.py')
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    compare(args.sound_data, module(args.extractor), Path(__file__).parent / 'bin/Release/net10.0/Probe.dll', args.output)
