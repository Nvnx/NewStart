using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NewStart.Services;

namespace NewStart.Effects
{
    /// <summary>
    /// Smears an element along the way it is moving, by as far as it moved in the last frame —
    /// what a camera shutter open for one frame would record. A menu travelling a few dozen pixels
    /// a frame reads as one continuous movement rather than a run of sharp copies, and the eye
    /// has nothing crisp to catch on while it is in flight.
    /// <para>
    /// The streak is a pixel shader, compiled once from the source below with the HLSL compiler
    /// every Windows 10 and 11 install carries. The compile runs on the thread pool — it used to
    /// run inside the menu window's constructor, on the UI thread, at start-up — and until it is
    /// done, or should the compiler not be available, a plain blur of comparable strength stands
    /// in for it.
    /// </para>
    /// </summary>
    internal sealed class MotionBlur
    {
        /// <summary>Longest streak, in device pixels, however fast the element moves.</summary>
        private const double MaxStreakPx = 72;

        private readonly UIElement _target;
        private StreakEffect?      _streak;
        private BlurEffect?        _fallback;
        private bool               _applied;

        public MotionBlur(UIElement target) => _target = target;

        /// <summary>The streak once its shader is ready; the plain blur until then, or for good without one.</summary>
        private Effect EffectNow()
        {
            if (_streak is null && StreakEffect.TryGetShader() is not null) _streak = new StreakEffect();

            return _streak ?? (Effect)(_fallback ??= new BlurEffect
            {
                KernelType    = KernelType.Gaussian,
                RenderingBias = RenderingBias.Performance,
            });
        }

        /// <summary>
        /// Streaks the element by (<paramref name="dxPx"/>, <paramref name="dyPx"/>) device pixels,
        /// the distance it moved this frame. Under a pixel, it is left sharp.
        /// </summary>
        public void Set(double dxPx, double dyPx)
        {
            double length = Math.Sqrt(dxPx * dxPx + dyPx * dyPx);
            if (length < 1)
            {
                Clear();
                return;
            }

            if (length > MaxStreakPx)
            {
                dxPx *= MaxStreakPx / length;
                dyPx *= MaxStreakPx / length;
                length = MaxStreakPx;
            }

            var effect = EffectNow();

            if (effect is StreakEffect streak) streak.Streak = new Point(dxPx, dyPx);
            else if (effect is BlurEffect blur) blur.Radius  = length / 2;

            if (!_applied || !ReferenceEquals(_target.Effect, effect)) _target.Effect = effect;

            _applied = true;
        }

        /// <summary>Back to sharp, and off the effect pipeline altogether.</summary>
        public void Clear()
        {
            if (!_applied) return;

            _applied       = false;
            _target.Effect = null;
        }

        /// <summary>
        /// Starts the shader compiling in the background, ahead of the first animation, and loads it
        /// on the UI thread at idle priority once compiled. Loading it lazily left that work, and its
        /// log line, inside the first frame of the first opening. UI thread.
        /// </summary>
        public static void Prepare()
        {
            if (StreakEffect.TryGetShader() is not null) return;

            var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            StreakEffect.WhenCompiled(() =>
                ui.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                               () => StreakEffect.TryGetShader()));
        }

        private sealed class StreakEffect : ShaderEffect
        {
            public static readonly DependencyProperty InputProperty =
                RegisterPixelShaderSamplerProperty("Input", typeof(StreakEffect), 0);

            public static readonly DependencyProperty StreakProperty =
                DependencyProperty.Register("Streak", typeof(Point), typeof(StreakEffect),
                    new UIPropertyMetadata(new Point(), PixelShaderConstantCallback(0)));

            private static Task<(byte[]? Bytes, string Target)>? _compiling;
            private static PixelShader? _shader;
            private static bool         _settled;

            /// <summary>
            /// The shader if it is ready, or null — still compiling, or not to be had at all. Starts
            /// the compile on first call. UI thread: the shader object is made and frozen here.
            /// </summary>
            public static PixelShader? TryGetShader()
            {
                if (_settled) return _shader;

                if (_compiling is null)
                {
                    // Asked here, on the UI thread, where the render tier can be read.
                    // Shader model 3 has room for enough taps that a long streak stays smooth; 2 is
                    // what software rendering runs, and caps out at sixteen.
                    bool sm3 = RenderCapability.IsPixelShaderVersionSupported(3, 0);
                    string target = sm3 ? "ps_3_0" : "ps_2_0";
                    string code   = Source.Replace("TAPS", sm3 ? "40" : "16");

                    _compiling = Task.Run(() => (Compile(code, target), target));
                    return null;
                }

                if (!_compiling.IsCompleted) return null;

                _settled = true;
                _shader  = _compiling.IsCompletedSuccessfully ? Load(_compiling.Result.Bytes, _compiling.Result.Target) : null;
                _compiling = null;
                return _shader;
            }

            /// <summary>Runs <paramref name="then"/> on the thread pool once a compile in progress ends.</summary>
            public static void WhenCompiled(Action then) =>
                _compiling?.ContinueWith(_ => then(), TaskScheduler.Default);

            public StreakEffect()
            {
                PixelShader                = _shader;
                DdxUvDdyUvRegisterIndex    = 1;
                UpdateShaderValue(InputProperty);
                UpdateShaderValue(StreakProperty);
            }

            public Brush Input
            {
                get => (Brush)GetValue(InputProperty);
                set => SetValue(InputProperty, value);
            }

            public Point Streak
            {
                get => (Point)GetValue(StreakProperty);
                set => SetValue(StreakProperty, value);
            }

            // Taps spread evenly along the streak, weighted toward its middle so the ends fade
            // rather than stop. c0 is the streak in device pixels; c1 is what one device pixel
            // comes to in texture coordinates, across (xy) and down (zw).
            private const string Source = @"
sampler2D input : register(s0);
float2 streak   : register(c0);
float4 duv      : register(c1);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 span = duv.xy * streak.x + duv.zw * streak.y;
    float4 sum  = 0;
    float  norm = 0;

    [unroll] for (int i = 0; i < TAPS; i++)
    {
        float f = (i + 0.5) / TAPS - 0.5;
        float w = 1.0 - abs(f) * 1.6;
        sum  += tex2D(input, uv + span * f) * w;
        norm += w;
    }

    return sum / norm;
}";

            // Thread pool.
            private static byte[]? Compile(string code, string target)
            {
                try
                {
                    byte[]? bytes = D3DCompiler.Compile(code, "main", target, out string? errors);
                    if (bytes is null)
                        LogService.Warn($"Motion blur shader did not compile ({errors?.Trim()}); using a plain blur.");
                    return bytes;
                }
                catch (Exception ex)
                {
                    LogService.Warn($"Motion blur shader unavailable ({ex.Message}); using a plain blur.");
                    return null;
                }
            }

            // UI thread.
            private static PixelShader? Load(byte[]? bytes, string target)
            {
                if (bytes is null) return null;

                try
                {
                    var shader = new PixelShader();
                    shader.SetStreamSource(new MemoryStream(bytes));
                    if (shader.CanFreeze) shader.Freeze();

                    LogService.Debug($"Motion blur shader compiled ({target}, {bytes.Length} bytes).");
                    return shader;
                }
                catch (Exception ex)
                {
                    LogService.Warn($"Motion blur shader unavailable ({ex.Message}); using a plain blur.");
                    return null;
                }
            }
        }

        private static class D3DCompiler
        {
            [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"),
             InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface ID3DBlob
            {
                [PreserveSig] IntPtr  GetBufferPointer();
                [PreserveSig] UIntPtr GetBufferSize();
            }

            [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
            private static extern int D3DCompile(
                byte[] srcData, UIntPtr srcDataSize, string? sourceName,
                IntPtr defines, IntPtr include, string entryPoint, string target,
                uint flags1, uint flags2,
                out ID3DBlob? code, out ID3DBlob? errorMsgs);

            private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1 << 15;

            public static byte[]? Compile(string source, string entry, string target, out string? errors)
            {
                byte[] src = System.Text.Encoding.ASCII.GetBytes(source);
                int hr = D3DCompile(src, (UIntPtr)src.Length, "MotionBlur", IntPtr.Zero, IntPtr.Zero,
                                    entry, target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0,
                                    out ID3DBlob? code, out ID3DBlob? messages);

                errors = messages is null ? null : Read(messages) is { } m ? System.Text.Encoding.ASCII.GetString(m) : null;
                if (messages is not null) Marshal.ReleaseComObject(messages);

                if (hr < 0 || code is null)
                {
                    errors ??= $"0x{hr:X8}";
                    return null;
                }

                byte[]? bytes = Read(code);
                Marshal.ReleaseComObject(code);
                return bytes;
            }

            private static byte[]? Read(ID3DBlob blob)
            {
                IntPtr ptr  = blob.GetBufferPointer();
                int    size = (int)blob.GetBufferSize();
                if (ptr == IntPtr.Zero || size <= 0) return null;

                var bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, size);
                return bytes;
            }
        }
    }
}
