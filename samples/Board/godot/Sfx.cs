using System;
using Godot;

namespace NeoBoard;

/// <summary>효과음: 소리 파일 없이 만들어 낸다. 진동도 함께.</summary>
public partial class Sfx : Node
{
    private const int Rate = 22050;
    private readonly AudioStreamPlayer _player = new() { Stream = new AudioStreamPolyphonic { Polyphony = 6 } };

    private static readonly AudioStreamWav HitSound = Tone(0.16, t => Math.Sin(2 * Math.PI * (420 + 900 * t) * t) * Math.Exp(-14 * t));
    private static readonly AudioStreamWav LossSound = Tone(0.4, t => Math.Sin(2 * Math.PI * (380 - 420 * t) * t) * Math.Exp(-6 * t));
    private static readonly AudioStreamWav FlipSound = Tone(0.07, t => (Random.Shared.NextDouble() * 2 - 1) * Math.Exp(-55 * t) * 0.6);
    private static readonly AudioStreamWav BellSound = Tone(1.1, t =>
        (Math.Sin(2 * Math.PI * 1320 * t) + 0.6 * Math.Sin(2 * Math.PI * 2790 * t) + 0.3 * Math.Sin(2 * Math.PI * 4210 * t)) / 1.9 * Math.Exp(-4.5 * t));
    private static readonly AudioStreamWav WrongSound = Tone(0.35, t => Math.Sign(Math.Sin(2 * Math.PI * 130 * t)) * 0.35 * Math.Exp(-5 * t));

    private static readonly AudioStreamWav TapSound = Tone(0.09, t => Math.Sin(2 * Math.PI * 240 * t) * Math.Exp(-45 * t));
    private static readonly AudioStreamWav TurnSound = Tone(0.35, t => Math.Sin(2 * Math.PI * (t < 0.12 ? 660 : 880) * t) * Math.Exp(-7 * (t < 0.12 ? t : t - 0.12)) * 0.5);
    private static readonly AudioStreamWav CoinSound = Tone(0.4, t => (Math.Sin(2 * Math.PI * 1760 * t) + 0.5 * Math.Sin(2 * Math.PI * 2640 * t)) * 0.5 * Math.Exp(-9 * t));
    private static readonly AudioStreamWav ShotSound = Tone(0.35, t => (Random.Shared.NextDouble() * 2 - 1) * Math.Exp(-16 * t));
    private static readonly AudioStreamWav DiceSound = Tone(0.55, t => (Random.Shared.NextDouble() * 2 - 1) * Math.Exp(-60 * (t % 0.09)) * (0.7 - t));

    public override void _Ready()
    {
        AddChild(_player);
        _player.Play();
    }

    public void Hit(bool mine) => Play(HitSound, mine ? 40 : 0);

    public void Loss(bool mine) => Play(LossSound, mine ? 250 : 0);

    public void Flip() => Play(FlipSound, 0);

    public void Bell(bool right, bool mine)
    {
        Play(BellSound, mine ? 60 : 0);
        if (!right) Play(WrongSound, mine ? 250 : 0);
    }

    /// <summary>카드 · 타일을 놓았다.</summary>
    public void Tap() => Play(TapSound, 0);

    /// <summary>내 차례가 왔다.</summary>
    public void Turn() => Play(TurnSound, 35);

    public void Coin() => Play(CoinSound, 0);

    public void Shot(bool mine) => Play(ShotSound, mine ? 200 : 0);

    public void Guess(bool right, bool mine) => Play(right ? TurnSound : WrongSound, mine ? 80 : 0);

    public void Dice(bool mine) => Play(DiceSound, mine ? 60 : 0);

    private void Play(AudioStreamWav sound, int vibrate)
    {
        if (_player.GetStreamPlayback() is AudioStreamPlaybackPolyphonic playback) playback.PlayStream(sound);
        if (vibrate > 0) Input.VibrateHandheld(vibrate);
    }

    private static AudioStreamWav Tone(double seconds, Func<double, double> wave)
    {
        var data = new byte[(int)(seconds * Rate) * 2];
        for (var i = 0; i < data.Length / 2; i++)
        {
            BitConverter.TryWriteBytes(data.AsSpan(i * 2), (short)(Math.Clamp(wave((double)i / Rate), -1, 1) * 22000));
        }

        return new AudioStreamWav { Data = data, Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate };
    }
}
