"""Synthesize and master 5 studio-grade 48 kHz / 16-bit PCM mono hero celebration SFX WAVs.

Outputs:
    Assets/_Project/Environments/Audio/Characters/MATT/SFX_MATT_CELEBRATE_05.wav
    Assets/_Project/Environments/Audio/Characters/ZOMBIE/SFX_ZOMBIE_CELEBRATE_05.wav
    Assets/_Project/Environments/Audio/Characters/GRANDMA/SFX_GRANDMA_CELEBRATE_05.wav
    Assets/_Project/Environments/Audio/Characters/KIM/SFX_KIM_CELEBRATE_05.wav
    Assets/_Project/Environments/Audio/Characters/TONG/SFX_TONG_CELEBRATE_05.wav

Each clip is 0.95 s, 48,000 Hz, 16-bit integer PCM mono, RMS-leveled near -16 LUFS and
soft-limited below -1.5 dBTP (final exact BS.1770 normalization is also run via Unity's
AudioIngestion.NormalizeAllVoiceWavsCli).
"""

import math
import os
import struct
import wave

SR = 48000
DUR = 0.95
N = int(SR * DUR)
ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
CHAR_AUDIO = os.path.join(ROOT, "Assets", "_Project", "Environments", "Audio", "Characters")


def env_ad(t, attack, decay, length=DUR):
    if t < 0.0 or t > length:
        return 0.0
    a = min(1.0, t / max(1e-4, attack))
    d = math.exp(-max(0.0, t - attack) / max(1e-4, decay))
    tail = min(1.0, (length - t) / 0.04)
    return a * d * tail


def brass_note(t, freq, brightness=5):
    s = 0.0
    for k in range(1, brightness + 1):
        s += math.sin(2.0 * math.pi * k * freq * t) / (k ** 1.15)
    return s


def master_and_write(entity, samples):
    # Target RMS around -16 dBFS (close to -16 LUFS mono), peak clamped <= -1.5 dBFS
    rms = math.sqrt(sum(x * x for x in samples) / max(1, len(samples)))
    gain = (10.0 ** (-16.0 / 20.0)) / max(1e-9, rms)
    peak_lim = 10.0 ** (-1.5 / 20.0)
    out = []
    for x in samples:
        y = x * gain
        if abs(y) > peak_lim:
            y = math.copysign(peak_lim * math.tanh(abs(y) / peak_lim), y)
        out.append(max(-peak_lim, min(peak_lim, y)))

    out_dir = os.path.join(CHAR_AUDIO, entity)
    os.makedirs(out_dir, exist_ok=True)
    path = os.path.join(out_dir, f"SFX_{entity}_Celebrate_05.wav")
    pcm = b"".join(struct.pack("<h", int(round(v * 32767.0))) for v in out)
    with wave.open(path, "wb") as wf:
        wf.setnchannels(1)
        wf.setsampwidth(2)
        wf.setframerate(SR)
        wf.writeframes(pcm)
    peak_db = 20.0 * math.log10(max(1e-9, max(abs(v) for v in out)))
    rms_db = 20.0 * math.log10(max(1e-9, math.sqrt(sum(v * v for v in out) / len(out))))
    print(f"[hero-sfx] {entity}: {path} ({len(pcm)} bytes, rms={rms_db:.2f} dBFS, peak={peak_db:.2f} dBFS)")


def gen_matt():
    # Bold brass power chord + sustained warm body (low crest factor so -16 LUFS passes <= -1.0 dBTP cleanly)
    buf = []
    for i in range(N):
        t = i / SR
        punch = math.sin(2.0 * math.pi * (105.0 * math.exp(-t * 10.0) + 52.0) * t) * env_ad(t, 0.008, 0.28)
        chord = (brass_note(t, 130.81, 4) + 0.85 * brass_note(t, 196.00, 4) + 0.75 * brass_note(t, 261.63, 3)) * env_ad(t, 0.02, 0.58)
        stab = brass_note(t - 0.14, 329.63, 3) * env_ad(t - 0.14, 0.02, 0.48) if t >= 0.14 else 0.0
        buf.append(math.tanh((0.45 * punch + 0.42 * chord + 0.35 * stab) * 1.45))
    return buf


def gen_zombie():
    # Gothic tubular bell + spooky harmonic shimmer
    buf = []
    partials = [(1.0, 1.0, 0.55), (2.0, 0.65, 0.42), (2.41, 0.48, 0.38), (3.85, 0.32, 0.28), (5.43, 0.22, 0.22)]
    for i in range(N):
        t = i / SR
        bell = 0.0
        for ratio, amp, dec in partials:
            bell += amp * math.sin(2.0 * math.pi * 220.0 * ratio * t) * env_ad(t, 0.004, dec)
        shimmer = math.sin(2.0 * math.pi * (659.25 + 14.0 * math.sin(2.0 * math.pi * 6.5 * t)) * t) * env_ad(t, 0.08, 0.36)
        sub = math.sin(2.0 * math.pi * 73.42 * t) * env_ad(t, 0.01, 0.32)
        buf.append(0.40 * bell + 0.22 * shimmer + 0.30 * sub)
    return buf


def gen_grandma():
    # Warm golden harp arpeggio + gentle chime bloom
    notes = [(0.00, 523.25), (0.09, 659.25), (0.18, 783.99), (0.27, 987.77), (0.36, 1046.50)]
    buf = []
    for i in range(N):
        t = i / SR
        s = 0.0
        for start, freq in notes:
            if t >= start:
                dt = t - start
                s += (math.sin(2.0 * math.pi * freq * dt) + 0.35 * math.sin(4.0 * math.pi * freq * dt)) * env_ad(dt, 0.006, 0.34)
        chime = math.sin(2.0 * math.pi * 1567.98 * max(0.0, t - 0.36)) * env_ad(t - 0.36, 0.01, 0.28) if t >= 0.36 else 0.0
        buf.append(0.32 * s + 0.25 * chime)
    return buf


def gen_kim():
    # Sleek bright synth riser + crisp falcon bell hit
    buf = []
    phase = 0.0
    for i in range(N):
        t = i / SR
        f_rise = 280.0 * (4.0 ** (min(t, 0.36) / 0.36))
        phase += 2.0 * math.pi * f_rise / SR
        riser = (math.sin(phase) + 0.4 * math.sin(2.0 * phase)) * env_ad(t, 0.04, 0.20, 0.42)
        dt = max(0.0, t - 0.32)
        bell = (math.sin(2.0 * math.pi * 1174.66 * dt) + 0.55 * math.sin(2.0 * math.pi * 1760.0 * dt) + 0.3 * math.sin(2.0 * math.pi * 2349.32 * dt)) * env_ad(t - 0.32, 0.003, 0.30) if t >= 0.32 else 0.0
        buf.append(0.38 * riser + 0.50 * bell)
    return buf


def gen_tong():
    # Playful bouncy marimba fanfare + sparkly high chime
    notes = [(0.00, 587.33), (0.10, 739.99), (0.20, 880.00), (0.30, 1174.66)]
    buf = []
    for i in range(N):
        t = i / SR
        s = 0.0
        for start, freq in notes:
            if t >= start:
                dt = t - start
                # Marimba fundamental + woody 4th partial
                s += (math.sin(2.0 * math.pi * freq * dt) * env_ad(dt, 0.003, 0.22)
                      + 0.38 * math.sin(2.0 * math.pi * freq * 3.98 * dt) * env_ad(dt, 0.002, 0.045))
        pop = math.sin(2.0 * math.pi * 1760.0 * max(0.0, t - 0.36)) * env_ad(t - 0.36, 0.004, 0.26) if t >= 0.36 else 0.0
        buf.append(0.42 * s + 0.28 * pop)
    return buf


def main():
    master_and_write("Matt", gen_matt())
    master_and_write("Zombie", gen_zombie())
    master_and_write("Grandma", gen_grandma())
    master_and_write("Kim", gen_kim())
    master_and_write("Tong", gen_tong())


if __name__ == "__main__":
    main()
