using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace ImageViewer.Effects
{
    public sealed class SharpenEffect : ShaderEffect
    {
        private const string ShaderResourceName = "ImageViewer.Effects.Sharpen.ps";

        private static readonly Lazy<PixelShader?> SharedShader = new(LoadShader);
        private static bool _shaderFailed;

        public static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty("Input", typeof(SharpenEffect), 0, SamplingMode.Bilinear);

        public static readonly DependencyProperty StrengthProperty =
            DependencyProperty.Register(
                nameof(Strength),
                typeof(double),
                typeof(SharpenEffect),
                new UIPropertyMetadata(0.4, PixelShaderConstantCallback(0), CoerceStrength));

        public static readonly DependencyProperty RadiusProperty =
            DependencyProperty.Register(
                nameof(Radius),
                typeof(double),
                typeof(SharpenEffect),
                new UIPropertyMetadata(1.0, PixelShaderConstantCallback(2), CoerceRadius));

        public const double MaxRadius = 8.0;

        static SharpenEffect()
        {
            PixelShader.InvalidPixelShaderEncountered += (_, _) =>
            {
                if (_shaderFailed)
                    return;
                _shaderFailed = true;
                Debug.WriteLine("銳化著色器無法執行，已停用。");
                ShaderFailed?.Invoke(null, EventArgs.Empty);
            };
        }

        public SharpenEffect()
        {
            PixelShader = SharedShader.Value;
            DdxUvDdyUvRegisterIndex = 1;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(StrengthProperty);
            UpdateShaderValue(RadiusProperty);
        }

        public static bool IsAvailable => !_shaderFailed && SharedShader.Value != null;

        public static event EventHandler? ShaderFailed;

        public static SharpenEffect? TryCreate(double strength, double radius = 1.0)
        {
            if (!IsAvailable)
                return null;
            return new SharpenEffect { Strength = strength, Radius = radius };
        }

        public Brush Input
        {
            get => (Brush)GetValue(InputProperty);
            set => SetValue(InputProperty, value);
        }

        public double Strength
        {
            get => (double)GetValue(StrengthProperty);
            set => SetValue(StrengthProperty, value);
        }

        public double Radius
        {
            get => (double)GetValue(RadiusProperty);
            set => SetValue(RadiusProperty, value);
        }

        private static object CoerceRadius(DependencyObject d, object value)
        {
            var v = (double)value;
            if (double.IsNaN(v) || double.IsInfinity(v))
                return 1.0;
            return Math.Clamp(v, 1.0, MaxRadius);
        }

        private static object CoerceStrength(DependencyObject d, object value)
        {
            var v = (double)value;
            if (double.IsNaN(v))
                return 0.0;
            return Math.Clamp(v, 0.0, 1.0);
        }

        private static PixelShader? LoadShader()
        {
            try
            {
                using var stream = typeof(SharpenEffect).Assembly.GetManifestResourceStream(ShaderResourceName);
                if (stream == null)
                {
                    Debug.WriteLine($"找不到銳化著色器資源 {ShaderResourceName}");
                    return null;
                }

                var shader = new PixelShader();
                shader.SetStreamSource(stream);
                shader.Freeze();
                return shader;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"載入銳化著色器失敗: {ex.Message}");
                return null;
            }
        }
    }
}
