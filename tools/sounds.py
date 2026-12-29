"""Makes Project Tracker's own sounds: python3 tools/sounds.py [folder for the .wav files and preview page]

One motif, a rising D5-A5, on a soft mallet: a wooden bar's fundamental with a little glass above it, a rounded attack and
a small room. Everything is synthesised here, so nobody else has these sounds and there is nothing to license.
Needs numpy and ffmpeg. Writes app/public/sounds/*.mp3 and prints the checks; stops if one fails.
"""
import pathlib, subprocess, sys, wave
import numpy as np

SR = 48_000
OUT = pathlib.Path(__file__).resolve().parent.parent / 'app/public/sounds'
D4, A4, D5, FS5, A5, D6 = 293.66, 440.0, 587.33, 739.99, 880.0, 1174.66


def mallet(freq, length, decay, glass):
    """One note. Bars ring at about 1, 4 and 10 times the fundamental; the upper ones are quiet and die first."""
    t = np.arange(int(length * SR)) / SR
    parts = [(1.0, 1.0, 1.0), (2.0, .10 * glass, .55), (3.98, .13 * glass, .28), (6.1, .02 * glass, .14)]
    x = sum(a * np.sin(2 * np.pi * freq * r * t) * np.exp(-t / (decay * d)) for r, a, d in parts if freq * r < 6000)
    x += .35 * np.sin(2 * np.pi * freq * 1.0018 * t + .4) * np.exp(-t / (decay * 1.15))  # a slow shimmer, as in real wood
    attack = int(.007 * SR)
    x[:attack] *= .5 - .5 * np.cos(np.pi * np.arange(attack) / attack)
    return x


def place(length, notes, decay=.16, glass=1.0):
    out = np.zeros(int(length * SR))
    for at, freq, level in notes:
        n = mallet(freq, length - at, decay, glass) * level
        i = int(at * SR)
        out[i:i + len(n)] += n[:len(out) - i]
    return out


def room(x, wet=.13, seed=7):
    """A light room: 180 ms of soft, dull, decaying echo."""
    n = int(.18 * SR)
    noise = np.random.default_rng(seed).standard_normal(n) * np.exp(-np.arange(n) / (.045 * SR))
    noise = np.convolve(noise, np.hanning(41) / np.hanning(41).sum(), 'same')
    noise /= np.sqrt((noise ** 2).sum())
    size = len(x) + n
    echo = np.fft.irfft(np.fft.rfft(x, size) * np.fft.rfft(noise, size), size)[:len(x)]
    return x + wet * np.concatenate([np.zeros(int(.012 * SR)), echo])[:len(x)]


def finish(x, peak_db, fade=.09):
    """Takes off what is above 6 kHz and below 120 Hz, fades the end to nothing and sets the peak."""
    f = np.fft.rfftfreq(len(x) * 2, 1 / SR)
    keep = 1 / (1 + (f / 5200) ** 12) * (1 - 1 / (1 + (f / 120) ** 6))
    x = np.fft.irfft(np.fft.rfft(x, len(x) * 2) * keep)[:len(x)]
    lead = int(.003 * SR); x[:lead] *= np.linspace(0, 1, lead)
    n = int(fade * SR); x[-n:] *= .5 + .5 * np.cos(np.pi * np.arange(n) / n)
    return x / np.abs(x).max() * 10 ** (peak_db / 20)


# Three ways to play the motif were compared by numbers (see `compare`); "wood" was kept.
CHARACTERS = {'wood': dict(decay=.15, glass=.8), 'glass': dict(decay=.22, glass=2.2), 'felt': dict(decay=.10, glass=.25)}


def make(character='wood'):
    c = CHARACTERS[character]
    s = lambda length, notes, peak=-6, **k: finish(room(place(length, notes, **{**c, **k})), peak)
    ring = place(3.0, [(0, D5, .9), (.16, A5, 1), (.62, D5, .8), (.78, A4, .9)], **{**c, 'decay': .24})
    return {
        'message': s(.48, [(0, D5, .85), (.095, A5, 1)]),
        'mention': s(.60, [(0, D5, .8), (.09, A5, .95), (.18, D6, .8)]),
        'task': s(.52, [(0, D4, .85), (.11, A4, 1), (.11, D5, .3)], decay=.17),
        'success': s(.70, [(0, A4, .7), (.10, D5, .8), (.20, FS5, .7), (.20, A5, .55)], peak=-9, decay=.2),
        'ring': finish(room(ring), -7, fade=.6),
    }


def check(name, x):
    power = np.abs(np.fft.rfft(x * np.hanning(len(x)))) ** 2
    f = np.fft.rfftfreq(len(x), 1 / SR)
    db = lambda v: 20 * np.log10(max(v, 1e-9))
    r = dict(ms=len(x) / SR * 1000, peak=db(np.abs(x).max()), rms=db(np.sqrt((x ** 2).mean())),
             above6k=10 * np.log10(power[f > 6000].sum() / power.sum() + 1e-12), centre=(f * power).sum() / power.sum(),
             start=db(np.abs(x[:24]).max()), end=db(np.abs(x[-24:]).max()), step=db(np.abs(np.diff(x)).max()),
             attack=np.argmax(np.abs(x) > .5 * np.abs(x).max()) / SR * 1000)
    print(f"{name:14}" + ' '.join(f'{k} {v:8.1f}' for k, v in r.items()))
    return r


def save(folder, name, x):
    p = folder / f'{name}.wav'
    with wave.open(str(p), 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes((x * 32767).round().astype('<i2').tobytes())
    return p


if __name__ == '__main__':
    tmp = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else '/tmp/pt-sounds'); tmp.mkdir(parents=True, exist_ok=True)
    OUT.mkdir(parents=True, exist_ok=True)
    print('Variants of the message sound'); [check(c, make(c)['message']) for c in CHARACTERS]
    print('Kept')
    for name, x in make().items():
        r = check(name, x)
        assert -9.5 < r['peak'] < -5.5 and r['above6k'] < -45 and r['start'] < -50 and r['end'] < -60, f'{name} failed its check'
        assert name == 'ring' or 250 <= r['ms'] <= 700, name
        mp3 = OUT / f'{name}.mp3'
        subprocess.run(['ffmpeg', '-y', '-loglevel', 'error', '-i', save(tmp, name, x), '-ac', '1', '-b:a', '80k', '-map_metadata', '-1', mp3], check=True)
        raw = subprocess.run(['ffmpeg', '-loglevel', 'error', '-i', mp3, '-f', 'f32le', '-ar', str(SR), '-'], capture_output=True, check=True).stdout
        back = np.frombuffer(raw, '<f4')
        peak = 20 * np.log10(np.abs(back).max())
        size = mp3.stat().st_size
        print(f"{'':14}mp3 {size} bytes, peak after decoding {peak:.1f} dB, first and last sample {abs(back[0]):.5f} {abs(back[-1]):.5f}")
        assert size < (40_000 if name == 'ring' else 15_000) and peak < -4.5
    for c in CHARACTERS:
        save(tmp, f'variant-{c}', make(c)['message'])
