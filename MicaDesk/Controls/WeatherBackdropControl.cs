using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MicaDesk.Services;

namespace MicaDesk.Controls;

/// <summary>
/// HyperOS-inspired real-time volumetric weather renderer using a procedural fBm noise shader
/// rendered to a compact GPU-upscaled WriteableBitmap (~24fps), with zero per-frame allocations
/// and complete resource release when paused/occluded.
/// </summary>
public sealed class WeatherBackdropControl : FrameworkElement
{
    private const double TargetFrameIntervalMs = 41.6; // ~24 fps (cinematic & ultra-low CPU)
    private const double FadeInDurationSec = 0.85;
    private const double FadeOutDurationSec = 0.25;

    // Compact offscreen shader resolution (smoothly bilinear-upscaled by WPF DirectX GPU)
    private const int BufW = 160;
    private const int BufH = 220;
    private const int TileSize = 256;
    private const int TileMask = TileSize - 1;

    private struct RainStreak
    {
        public double X;
        public double Y;
        public double Speed;
        public double Length;
        public int Layer; // 0=far, 1=mid, 2=near
    }

    private struct SnowParticle
    {
        public double X;
        public double Y;
        public double SpeedY;
        public double Radius;
        public double SwayAmp;
        public double SwayFreq;
        public double Phase;
        public int Layer;
    }

    private struct SkyStar
    {
        public double X; // normalized 0..1
        public double Y; // normalized 0..1
        public double Radius;
        public double Phase;
        public double Freq;
        public double BaseAlpha;
    }

    private readonly Random _rng = new();
    private readonly Stopwatch _clock = new();

    private WeatherSceneType _scene = WeatherSceneType.None;
    private bool _isDay = true;
    private bool _isLightTheme;
    private bool _isSubscribed;
    private bool _isFadingOut;
    private double _fadeAlpha;
    private double _lastFrameMs;
    private double _simTimeSec;

    // Volumetric shader buffers (lazily allocated on Start, freed to null on Stop)
    private WriteableBitmap? _bitmap;
    private byte[]? _pixels;
    private float[]? _fbmTileA; // 5-octave seamless billowy cloud noise
    private float[]? _fbmTileB; // secondary detail/turbulence noise

    // Subtle crisp atmospheric overlays (only for rain / snow / stars / meteors)
    private RainStreak[]? _rain;
    private SnowParticle[]? _snow;
    private SkyStar[]? _stars;

    // Shooting star state (ClearNight)
    private bool _meteorActive;
    private double _meteorX, _meteorY, _meteorVx, _meteorVy, _meteorAge, _meteorLife;
    private double _nextMeteorTime;

    // Internal cloud-to-cloud sheet lightning state (Thunderstorm)
    private double _nextLightningTime;
    private double _lightningAge = 99.0;
    private double _lightningCenterX = 0.6;
    private double _lightningCenterY = 0.25;

    // Frozen overlay brushes/pens
    private Pen? _rainPenFar;
    private Pen? _rainPenMid;
    private Pen? _rainPenNear;
    private Pen? _meteorPen;
    private Brush? _starBrush;
    private Brush? _snowBrushFar;
    private Brush? _snowBrushMid;
    private Brush? _snowBrushNear;

    public bool IsActive => _isSubscribed && !_isFadingOut;

    public WeatherBackdropControl()
    {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        Opacity = 0.0;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }

    public void Start(WeatherSceneType scene, bool isDay, bool isLightTheme)
    {
        if (scene == WeatherSceneType.None)
        {
            StopAndFadeOut(immediate: true);
            return;
        }

        bool changed = _scene != scene || _isDay != isDay || _isLightTheme != isLightTheme || _bitmap == null;
        _scene = scene;
        _isDay = isDay;
        _isLightTheme = isLightTheme;
        _isFadingOut = false;

        if (changed)
        {
            EnsureShaderBuffers();
            RebuildOverlayBrushes();
            AllocateParticles();
            RenderShaderFrame();
        }

        Visibility = Visibility.Visible;
        if (!_isSubscribed)
        {
            _clock.Restart();
            _lastFrameMs = -TargetFrameIntervalMs;
            _isSubscribed = true;
            CompositionTarget.Rendering += OnRenderTick;
        }
    }

    public void UpdateSceneIfRunning(WeatherSceneType scene, bool isDay, bool isLightTheme)
    {
        if (!_isSubscribed || _isFadingOut) return;
        if (scene == WeatherSceneType.None)
        {
            StopAndFadeOut(immediate: false);
            return;
        }

        if (_scene != scene || _isDay != isDay || _isLightTheme != isLightTheme)
        {
            _scene = scene;
            _isDay = isDay;
            _isLightTheme = isLightTheme;
            EnsureShaderBuffers();
            RebuildOverlayBrushes();
            AllocateParticles();
            RenderShaderFrame();
            InvalidateVisual();
        }
    }

    public void StopAndFadeOut(bool immediate = false)
    {
        if (immediate || !_isSubscribed || _fadeAlpha <= 0.01)
        {
            ReleaseResourcesImmediate();
            return;
        }

        _isFadingOut = true;
    }

    private void ReleaseResourcesImmediate()
    {
        if (_isSubscribed)
        {
            CompositionTarget.Rendering -= OnRenderTick;
            _isSubscribed = false;
        }

        _clock.Stop();
        _isFadingOut = false;
        _fadeAlpha = 0.0;
        Opacity = 0.0;
        Visibility = Visibility.Collapsed;

        // Completely release bitmap, noise tiles, and particle arrays (0% CPU/GPU/RAM overhead)
        _bitmap = null;
        _pixels = null;
        _fbmTileA = null;
        _fbmTileB = null;
        _rain = null;
        _snow = null;
        _stars = null;
        InvalidateVisual();
    }

    private void EnsureShaderBuffers()
    {
        _bitmap ??= new WriteableBitmap(BufW, BufH, 96, 96, PixelFormats.Pbgra32, null);
        _pixels ??= new byte[BufW * BufH * 4];
        if (_fbmTileA == null || _fbmTileB == null)
        {
            _fbmTileA = GenerateSeamlessFbmTile(seed: 1337, baseFreq: 4, octaves: 5);
            _fbmTileB = GenerateSeamlessFbmTile(seed: 7919, baseFreq: 6, octaves: 4);
        }
    }

    private void OnRenderTick(object? sender, EventArgs e)
    {
        double nowMs = _clock.Elapsed.TotalMilliseconds;
        double dtMs = nowMs - _lastFrameMs;
        if (dtMs < TargetFrameIntervalMs)
        {
            return;
        }

        _lastFrameMs = nowMs;
        double dt = Math.Clamp(dtMs / 1000.0, 0.01, 0.09);
        _simTimeSec += dt;

        if (_isFadingOut)
        {
            _fadeAlpha -= dt / FadeOutDurationSec;
            if (_fadeAlpha <= 0.0)
            {
                ReleaseResourcesImmediate();
                return;
            }
            Opacity = _fadeAlpha;
        }
        else if (_fadeAlpha < 1.0)
        {
            _fadeAlpha = Math.Min(1.0, _fadeAlpha + dt / FadeInDurationSec);
            Opacity = 1.0 - Math.Pow(1.0 - _fadeAlpha, 2.4);
        }

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 10 || h < 10) return;

        StepParticles(dt, w, h);
        RenderShaderFrame();
        InvalidateVisual();
    }

    private void AllocateParticles()
    {
        _rain = null;
        _snow = null;
        _stars = null;
        _meteorActive = false;
        _lightningAge = 99.0;

        double w = ActualWidth > 20 ? ActualWidth : 368.0;
        double h = ActualHeight > 20 ? ActualHeight : 420.0;

        switch (_scene)
        {
            case WeatherSceneType.ClearNight:
                // Pinpoint realistic stars concentrated in the upper sky (never cluttering lower cards)
                _stars = new SkyStar[38];
                for (int i = 0; i < _stars.Length; i++)
                {
                    double ny = Math.Pow(_rng.NextDouble(), 1.55) * 0.62; // denser near top
                    _stars[i] = new SkyStar
                    {
                        X = 0.04 + _rng.NextDouble() * 0.92,
                        Y = 0.03 + ny,
                        Radius = 0.45 + _rng.NextDouble() * 0.65,
                        Phase = _rng.NextDouble() * Math.PI * 2.0,
                        Freq = 0.6 + _rng.NextDouble() * 1.4,
                        BaseAlpha = (0.35 + _rng.NextDouble() * 0.55) * (1.0 - ny * 0.95)
                    };
                }
                _nextMeteorTime = _simTimeSec + 3.0 + _rng.NextDouble() * 5.0;
                break;

            case WeatherSceneType.Drizzle:
                InitRain(w, h, 28, fast: false);
                break;

            case WeatherSceneType.Rain:
                InitRain(w, h, 52, fast: true);
                break;

            case WeatherSceneType.Thunderstorm:
                InitRain(w, h, 66, fast: true);
                _nextLightningTime = _simTimeSec + 2.8 + _rng.NextDouble() * 4.5;
                break;

            case WeatherSceneType.Snow:
                _snow = new SnowParticle[38];
                for (int i = 0; i < _snow.Length; i++)
                {
                    int layer = i < 16 ? 0 : (i < 30 ? 1 : 2);
                    _snow[i] = new SnowParticle
                    {
                        X = _rng.NextDouble() * w,
                        Y = _rng.NextDouble() * h,
                        SpeedY = layer switch { 0 => 15 + _rng.NextDouble() * 10, 1 => 26 + _rng.NextDouble() * 14, _ => 40 + _rng.NextDouble() * 18 },
                        Radius = layer switch { 0 => 1.1 + _rng.NextDouble() * 0.7, 1 => 1.8 + _rng.NextDouble() * 0.9, _ => 2.7 + _rng.NextDouble() * 1.1 },
                        SwayAmp = 6.0 + _rng.NextDouble() * 12.0,
                        SwayFreq = 0.6 + _rng.NextDouble() * 0.9,
                        Phase = _rng.NextDouble() * Math.PI * 2.0,
                        Layer = layer
                    };
                }
                break;
        }
    }

    private void InitRain(double w, double h, int count, bool fast)
    {
        _rain = new RainStreak[count];
        for (int i = 0; i < count; i++)
        {
            int layer = i < count * 0.45 ? 0 : (i < count * 0.82 ? 1 : 2);
            double scale = fast ? 1.0 : 0.62;
            _rain[i] = new RainStreak
            {
                X = _rng.NextDouble() * (w + 80) - 10,
                Y = _rng.NextDouble() * h,
                Speed = (layer switch { 0 => 240, 1 => 370, _ => 520 } + _rng.NextDouble() * 90) * scale,
                Length = (layer switch { 0 => 9, 1 => 15, _ => 22 } + _rng.NextDouble() * 5) * (fast ? 1.0 : 0.72),
                Layer = layer
            };
        }
    }

    private void RebuildOverlayBrushes()
    {
        bool light = _isLightTheme && _isDay;
        _rainPenFar = CreateFrozenPen(light ? Color.FromArgb(0x28, 0x3A, 0x5E, 0x86) : Color.FromArgb(0x28, 0x9C, 0xC4, 0xEE), 0.7);
        _rainPenMid = CreateFrozenPen(light ? Color.FromArgb(0x44, 0x34, 0x58, 0x82) : Color.FromArgb(0x48, 0xB8, 0xDA, 0xFC), 0.95);
        _rainPenNear = CreateFrozenPen(light ? Color.FromArgb(0x64, 0x2C, 0x50, 0x7A) : Color.FromArgb(0x6E, 0xD4, 0xEC, 0xFF), 1.2);
        _meteorPen = CreateFrozenPen(Color.FromArgb(0xB8, 0xE2, 0xEE, 0xFF), 1.0);
        _starBrush = CreateFrozenBrush(Color.FromArgb(0xE8, 0xE8, 0xF0, 0xFF));
        _snowBrushFar = CreateRadialSoftBrush(Color.FromArgb(0x48, 0xE6, 0xF2, 0xFF));
        _snowBrushMid = CreateRadialSoftBrush(Color.FromArgb(0x74, 0xF2, 0xF8, 0xFF));
        _snowBrushNear = CreateRadialSoftBrush(Color.FromArgb(0xA4, 0xFF, 0xFF, 0xFF));
    }

    private void StepParticles(double dt, double w, double h)
    {
        if (_rain != null)
        {
            const double windSlope = -0.16;
            for (int i = 0; i < _rain.Length; i++)
            {
                ref var d = ref _rain[i];
                d.Y += d.Speed * dt;
                d.X += d.Speed * windSlope * dt;
                if (d.Y > h + d.Length)
                {
                    d.Y = -d.Length - _rng.NextDouble() * 40;
                    d.X = _rng.NextDouble() * (w + 80);
                }
            }
        }

        if (_snow != null)
        {
            for (int i = 0; i < _snow.Length; i++)
            {
                ref var s = ref _snow[i];
                s.Y += s.SpeedY * dt;
                s.X += Math.Sin(_simTimeSec * s.SwayFreq + s.Phase) * s.SwayAmp * dt;
                if (s.Y > h + 8)
                {
                    s.Y = -6;
                    s.X = _rng.NextDouble() * w;
                }
                if (s.X < -8) s.X = w + 6;
                else if (s.X > w + 8) s.X = -6;
            }
        }

        if (_scene == WeatherSceneType.ClearNight)
        {
            if (!_meteorActive && _simTimeSec >= _nextMeteorTime)
            {
                _meteorActive = true;
                _meteorX = w * (0.48 + _rng.NextDouble() * 0.45);
                _meteorY = h * (0.04 + _rng.NextDouble() * 0.18);
                _meteorVx = -(210 + _rng.NextDouble() * 120);
                _meteorVy = 95 + _rng.NextDouble() * 70;
                _meteorAge = 0;
                _meteorLife = 0.48 + _rng.NextDouble() * 0.25;
            }
            else if (_meteorActive)
            {
                _meteorAge += dt;
                _meteorX += _meteorVx * dt;
                _meteorY += _meteorVy * dt;
                if (_meteorAge >= _meteorLife)
                {
                    _meteorActive = false;
                    _nextMeteorTime = _simTimeSec + 4.5 + _rng.NextDouble() * 7.0;
                }
            }
        }

        if (_scene == WeatherSceneType.Thunderstorm)
        {
            _lightningAge += dt;
            if (_simTimeSec >= _nextLightningTime)
            {
                _lightningAge = 0;
                _nextLightningTime = _simTimeSec + 4.5 + _rng.NextDouble() * 6.5;
                _lightningCenterX = 0.25 + _rng.NextDouble() * 0.55;
                _lightningCenterY = 0.14 + _rng.NextDouble() * 0.22;
            }
        }
    }

    /// <summary>
    /// Renders HyperOS-style volumetric fBm clouds, atmospheric sky gradients, sun/moon scattering,
    /// and internal cloud lightning directly into the Pbgra32 offscreen shader buffer.
    /// </summary>
    private void RenderShaderFrame()
    {
        if (_bitmap == null || _pixels == null || _fbmTileA == null || _fbmTileB == null) return;

        float t = (float)_simTimeSec;
        float[] tileA = _fbmTileA;
        float[] tileB = _fbmTileB;
        byte[] buf = _pixels;

        bool nightMode = !_isDay || _scene == WeatherSceneType.ClearNight;

        // Scene palette: Sky top/bottom, Cloud lit rim, Cloud shadow belly, Cloud density, Alpha ceiling
        float skyTopR, skyTopG, skyTopB;
        float skyBotR, skyBotG, skyBotB;
        float cldLitR, cldLitG, cldLitB;
        float cldShdR, cldShdG, cldShdB;
        float cloudCoverage = 0.0f;
        float cloudContrast = 1.0f;
        float speedA = 5.5f;
        float speedB = 9.0f;
        float maxAlpha = 0.88f;
        float sunGlowStrength = 0.0f;
        float moonGlowStrength = 0.0f;

        switch (_scene)
        {
            case WeatherSceneType.SunnyDay:
                skyTopR = 32; skyTopG = 92; skyTopB = 168;
                skyBotR = 64; skyBotG = 128; skyBotB = 186;
                cldLitR = 255; cldLitG = 250; cldLitB = 242;
                cldShdR = 148; cldShdG = 184; cldShdB = 222;
                cloudCoverage = 0.40f; // sparse, light decorative fair-weather clouds
                cloudContrast = 1.15f;
                speedA = 3.6f; speedB = 5.6f;
                maxAlpha = 0.78f;
                sunGlowStrength = 1.0f;
                break;

            case WeatherSceneType.ClearNight:
                skyTopR = 10; skyTopG = 14; skyTopB = 36;
                skyBotR = 20; skyBotG = 26; skyBotB = 56;
                cldLitR = 82; cldLitG = 96; cldLitB = 148;
                cldShdR = 16; cldShdG = 20; cldShdB = 44;
                cloudCoverage = 0.36f; // very sparse decorative moonlit wisps
                cloudContrast = 0.95f;
                speedA = 2.6f; speedB = 4.2f;
                maxAlpha = 0.84f;
                moonGlowStrength = 0.85f;
                break;

            case WeatherSceneType.Cloudy:
                if (nightMode)
                {
                    // Exact HyperOS Night Cloudy look (deep midnight indigo + billowy moonlit clouds)
                    skyTopR = 11; skyTopG = 14; skyTopB = 34;
                    skyBotR = 22; skyBotG = 25; skyBotB = 50;
                    cldLitR = 88; cldLitG = 96; cldLitB = 136;
                    cldShdR = 15; cldShdG = 18; cldShdB = 38;
                    moonGlowStrength = 0.45f;
                }
                else
                {
                    skyTopR = 54; skyTopG = 92; skyTopB = 138;
                    skyBotR = 82; skyBotG = 112; skyBotB = 148;
                    cldLitR = 238; cldLitG = 244; cldLitB = 252;
                    cldShdR = 78; cldShdG = 96; cldShdB = 122;
                    sunGlowStrength = 0.35f;
                }
                cloudCoverage = 0.66f;
                cloudContrast = 1.35f;
                speedA = 5.2f; speedB = 8.4f;
                maxAlpha = 0.88f;
                break;

            case WeatherSceneType.Overcast:
                if (nightMode)
                {
                    skyTopR = 14; skyTopG = 17; skyTopB = 30;
                    skyBotR = 24; skyBotG = 28; skyBotB = 42;
                    cldLitR = 76; cldLitG = 84; cldLitB = 104;
                    cldShdR = 18; cldShdG = 21; cldShdB = 32;
                }
                else
                {
                    skyTopR = 74; skyTopG = 86; skyTopB = 102;
                    skyBotR = 96; skyBotG = 106; skyBotB = 118;
                    cldLitR = 186; cldLitG = 194; cldLitB = 204;
                    cldShdR = 64; cldShdG = 72; cldShdB = 86;
                }
                cloudCoverage = 0.82f;
                cloudContrast = 1.25f;
                speedA = 4.5f; speedB = 7.2f;
                maxAlpha = 0.88f;
                break;

            case WeatherSceneType.Drizzle:
            case WeatherSceneType.Rain:
                skyTopR = 14; skyTopG = 22; skyTopB = 42;
                skyBotR = 24; skyBotG = 34; skyBotB = 56;
                cldLitR = 74; cldLitG = 94; cldLitB = 126;
                cldShdR = 14; cldShdG = 20; cldShdB = 36;
                cloudCoverage = 0.78f;
                cloudContrast = 1.3f;
                speedA = 7.5f; speedB = 12.0f;
                maxAlpha = 0.88f;
                break;

            case WeatherSceneType.Thunderstorm:
                skyTopR = 10; skyTopG = 12; skyTopB = 26;
                skyBotR = 18; skyBotG = 22; skyBotB = 38;
                cldLitR = 66; cldLitG = 76; cldLitB = 108;
                cldShdR = 10; cldShdG = 12; cldShdB = 24;
                cloudCoverage = 0.86f;
                cloudContrast = 1.45f;
                speedA = 9.5f; speedB = 15.0f;
                maxAlpha = 0.92f;
                break;

            case WeatherSceneType.Snow:
                skyTopR = 28; skyTopG = 46; skyTopB = 74;
                skyBotR = 46; skyBotG = 66; skyBotB = 96;
                cldLitR = 204; cldLitG = 220; cldLitB = 238;
                cldShdR = 42; cldShdG = 58; cldShdB = 84;
                cloudCoverage = 0.62f;
                cloudContrast = 1.0f;
                speedA = 3.8f; speedB = 6.2f;
                maxAlpha = 0.84f;
                break;

            case WeatherSceneType.Fog:
                skyTopR = 52; skyTopG = 62; skyTopB = 76;
                skyBotR = 76; skyBotG = 86; skyBotB = 98;
                cldLitR = 188; cldLitG = 198; cldLitB = 210;
                cldShdR = 58; cldShdG = 68; cldShdB = 82;
                cloudCoverage = 0.76f;
                cloudContrast = 0.8f;
                speedA = 2.8f; speedB = -3.6f;
                maxAlpha = 0.82f;
                break;

            default:
                return;
        }

        // Compute internal cloud sheet lightning intensity (double-pulse)
        float lightning = 0.0f;
        if (_scene == WeatherSceneType.Thunderstorm)
        {
            if (_lightningAge < 0.11)
            {
                lightning = (float)Math.Sin(_lightningAge / 0.11 * Math.PI);
            }
            else if (_lightningAge >= 0.16 && _lightningAge < 0.30)
            {
                lightning = 0.65f * (float)Math.Sin((_lightningAge - 0.16) / 0.14 * Math.PI);
            }
        }

        float offAX = t * speedA;
        float offAY = t * 0.9f;
        float offBX = t * speedB + 64.0f;
        float offBY = t * 1.6f + 37.0f;
        float lightX = (float)_lightningCenterX;
        float lightY = (float)_lightningCenterY;
        float sunPulse = 1.0f + 0.06f * (float)Math.Sin(t * 0.7);
        float beamShift = (float)Math.Sin(t * 0.25) * 0.08f;

        for (int y = 0; y < BufH; y++)
        {
            float ny = (float)y / (BufH - 1);
            // Sky gradient
            float baseR = skyTopR + (skyBotR - skyTopR) * ny;
            float baseG = skyTopG + (skyBotG - skyTopG) * ny;
            float baseB = skyTopB + (skyBotB - skyTopB) * ny;

            // Clouds are richest in the upper 65% of the card and gently dissolve toward the bottom
            float cloudVerticalMask = _scene == WeatherSceneType.Fog
                ? (0.55f + 0.45f * (float)Math.Sin(ny * Math.PI))
                : Math.Clamp(1.18f - ny * 1.05f, 0.0f, 1.0f);

            // Smooth vertical alpha taper: deep atmospheric sky at top, gently translucent at bottom
            float rowAlpha = maxAlpha * (1.0f - ny * 0.34f);

            float vA = ny * 170.0f + offAY;
            float vB = ny * 210.0f + offBY;
            int rowOffset = y * BufW * 4;

            for (int x = 0; x < BufW; x++)
            {
                float nx = (float)x / (BufW - 1);
                float r = baseR;
                float g = baseG;
                float b = baseB;

                // Sample 2 parallax fBm layers with slight domain warping for billowy organic clouds
                float uA = nx * 195.0f + offAX;
                float n1 = SampleTileBilinear(tileA, uA, vA);
                float uB = nx * 240.0f + offBX + (n1 - 0.5f) * 26.0f;
                float n2 = SampleTileBilinear(tileB, uB, vB + (n1 - 0.5f) * 18.0f);

                float rawDensity = n1 * 0.65f + n2 * 0.35f;
                float threshold = 1.0f - cloudCoverage;
                float density = Math.Clamp((rawDensity - threshold) / Math.Max(0.18f, 1.0f - threshold) * cloudContrast, 0.0f, 1.0f);
                // Smoothstep for soft natural cloud edges
                density = density * density * (3.0f - 2.0f * density) * cloudVerticalMask;

                if (density > 0.004f)
                {
                    // Directional self-shadowing / rim-lighting: sample slightly toward top-right light source
                    float nLit = SampleTileBilinear(tileA, uA + 8.0f, vA - 9.0f) * 0.65f +
                                 SampleTileBilinear(tileB, uB + 6.0f, vB - 7.0f) * 0.35f;
                    float ridge = Math.Clamp(0.42f + (rawDensity - nLit) * 3.2f + (1.0f - ny) * 0.18f, 0.0f, 1.0f);

                    float cR = cldShdR + (cldLitR - cldShdR) * ridge;
                    float cG = cldShdG + (cldLitG - cldShdG) * ridge;
                    float cB = cldShdB + (cldLitB - cldShdB) * ridge;

                    // Internal thunderstorm lightning illuminates cloud ridges from within!
                    if (lightning > 0.01f)
                    {
                        float dxL = nx - lightX;
                        float dyL = (ny - lightY) * 1.25f;
                        float dist2 = dxL * dxL + dyL * dyL;
                        float glow = lightning * (float)Math.Exp(-dist2 * 5.2f) * (0.45f + 0.85f * ridge);
                        cR += 185.0f * glow;
                        cG += 205.0f * glow;
                        cB += 245.0f * glow;
                    }

                    r = r + (cR - r) * density;
                    g = g + (cG - g) * density;
                    b = b + (cB - b) * density;
                }

                // Atmospheric sun scattering & subtle diagonal light shafts (SunnyDay / Day Cloudy)
                if (sunGlowStrength > 0.01f)
                {
                    float dx = (nx - 0.88f) * 1.15f;
                    float dy = (ny - 0.08f) * 1.35f;
                    float d2 = dx * dx + dy * dy;
                    float glow = sunGlowStrength * sunPulse * (float)Math.Exp(-d2 * 3.6f);
                    float core = sunGlowStrength * sunPulse * (float)Math.Exp(-d2 * 18.0f);

                    // Soft diagonal Rayleigh sunbeam shaft
                    float shaftCoord = (nx - 0.82f) + (ny - 0.05f) * 0.55f + beamShift;
                    float shaft = sunGlowStrength * 0.22f * (float)Math.Exp(-shaftCoord * shaftCoord * 16.0f) * (1.0f - ny * 0.85f);

                    r += 255.0f * (glow * 0.34f + core * 0.42f + shaft);
                    g += 215.0f * (glow * 0.28f + core * 0.36f + shaft * 0.9f);
                    b += 135.0f * (glow * 0.14f + core * 0.22f + shaft * 0.55f);
                }

                // Atmospheric moonlight halo (ClearNight / Night Cloudy)
                if (moonGlowStrength > 0.01f)
                {
                    float dx = (nx - 0.84f) * 1.1f;
                    float dy = (ny - 0.14f) * 1.35f;
                    float d2 = dx * dx + dy * dy;
                    float halo = moonGlowStrength * (float)Math.Exp(-d2 * 4.5f);
                    r += 110.0f * halo * 0.42f;
                    g += 145.0f * halo * 0.46f;
                    b += 225.0f * halo * 0.54f;
                }

                // Write premultiplied BGRA (Pbgra32)
                float a = rowAlpha;
                int idx = rowOffset + x * 4;
                buf[idx + 0] = (byte)Math.Clamp(b * a, 0.0f, 255.0f);
                buf[idx + 1] = (byte)Math.Clamp(g * a, 0.0f, 255.0f);
                buf[idx + 2] = (byte)Math.Clamp(r * a, 0.0f, 255.0f);
                buf[idx + 3] = (byte)Math.Clamp(a * 255.0f, 0.0f, 255.0f);
            }
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, BufW, BufH), buf, BufW * 4, 0);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_isSubscribed || _bitmap == null || _scene == WeatherSceneType.None) return;
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 10 || h < 10) return;

        // 1. Draw GPU-upscaled volumetric fBm sky & cloud shader
        dc.DrawImage(_bitmap, new Rect(0, 0, w, h));

        // 2. Crisp thin particle overlays (only where appropriate)
        if (_stars != null && _starBrush != null)
        {
            for (int i = 0; i < _stars.Length; i++)
            {
                ref var s = ref _stars[i];
                double twinkle = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(_simTimeSec * s.Freq + s.Phase));
                dc.PushOpacity(s.BaseAlpha * twinkle);
                dc.DrawEllipse(_starBrush, null, new Point(s.X * w, s.Y * h), s.Radius, s.Radius);
                dc.Pop();
            }

            if (_meteorActive && _meteorPen != null)
            {
                double p = _meteorAge / Math.Max(0.01, _meteorLife);
                double op = Math.Sin(p * Math.PI) * 0.8;
                var head = new Point(_meteorX, _meteorY);
                var tail = new Point(_meteorX - _meteorVx * 0.10, _meteorY - _meteorVy * 0.10);
                dc.PushOpacity(op);
                dc.DrawLine(_meteorPen, head, tail);
                dc.Pop();
            }
        }

        if (_rain != null)
        {
            const double windSlope = -0.16;
            for (int i = 0; i < _rain.Length; i++)
            {
                ref var d = ref _rain[i];
                var pen = d.Layer switch { 0 => _rainPenFar, 1 => _rainPenMid, _ => _rainPenNear };
                if (pen == null) continue;
                dc.DrawLine(pen, new Point(d.X, d.Y), new Point(d.X + d.Length * windSlope, d.Y + d.Length));
            }
        }

        if (_snow != null)
        {
            for (int i = 0; i < _snow.Length; i++)
            {
                ref var s = ref _snow[i];
                var brush = s.Layer switch { 0 => _snowBrushFar, 1 => _snowBrushMid, _ => _snowBrushNear };
                if (brush == null) continue;
                dc.DrawEllipse(brush, null, new Point(s.X, s.Y), s.Radius, s.Radius);
            }
        }
    }

    private static float SampleTileBilinear(float[] tile, float fx, float fy)
    {
        int x0 = (int)MathF.Floor(fx);
        int y0 = (int)MathF.Floor(fy);
        float tx = fx - x0;
        float ty = fy - y0;

        int ix0 = x0 & TileMask;
        int iy0 = y0 & TileMask;
        int ix1 = (ix0 + 1) & TileMask;
        int iy1 = (iy0 + 1) & TileMask;

        int row0 = iy0 << 8;
        int row1 = iy1 << 8;

        float v00 = tile[row0 + ix0];
        float v10 = tile[row0 + ix1];
        float v01 = tile[row1 + ix0];
        float v11 = tile[row1 + ix1];

        float a = v00 + (v10 - v00) * tx;
        float b = v01 + (v11 - v01) * tx;
        return a + (b - a) * ty;
    }

    private static float[] GenerateSeamlessFbmTile(int seed, int baseFreq, int octaves)
    {
        var result = new float[TileSize * TileSize];
        float maxAmp = 0.0f;
        float amp = 0.5f;
        int freq = baseFreq;

        for (int o = 0; o < octaves; o++)
        {
            var grid = new float[freq * freq];
            uint state = (uint)(seed + o * 1013904223);
            for (int i = 0; i < grid.Length; i++)
            {
                state = state * 1664525u + 1013904223u;
                grid[i] = ((state >> 8) & 0xFFFFFF) / 16777216.0f;
            }

            float invSize = (float)freq / TileSize;
            for (int y = 0; y < TileSize; y++)
            {
                float gy = y * invSize;
                int y0 = (int)gy;
                int y1 = (y0 + 1) % freq;
                float ty = Smoothstep(gy - y0);
                int row0 = y0 * freq;
                int row1 = y1 * freq;
                int outRow = y << 8;

                for (int x = 0; x < TileSize; x++)
                {
                    float gx = x * invSize;
                    int x0 = (int)gx;
                    int x1 = (x0 + 1) % freq;
                    float tx = Smoothstep(gx - x0);

                    float c00 = grid[row0 + x0];
                    float c10 = grid[row0 + x1];
                    float c01 = grid[row1 + x0];
                    float c11 = grid[row1 + x1];

                    float a = c00 + (c10 - c00) * tx;
                    float b = c01 + (c11 - c01) * tx;
                    result[outRow + x] += (a + (b - a) * ty) * amp;
                }
            }

            maxAmp += amp;
            amp *= 0.5f;
            freq *= 2;
        }

        float norm = 1.0f / maxAmp;
        for (int i = 0; i < result.Length; i++)
        {
            result[i] *= norm;
        }

        return result;
    }

    private static float Smoothstep(float t) => t * t * (3.0f - 2.0f * t);

    private static Brush CreateRadialSoftBrush(Color centerColor)
    {
        var g = new RadialGradientBrush(centerColor, Colors.Transparent);
        g.GradientStops.Insert(1, new GradientStop(Color.FromArgb((byte)(centerColor.A * 0.4), centerColor.R, centerColor.G, centerColor.B), 0.55));
        g.Freeze();
        return g;
    }

    private static Brush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        var p = new Pen(b, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }
}
