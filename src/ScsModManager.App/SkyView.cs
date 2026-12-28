using System.Numerics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <param name="Day">Картинки в раскладке игры, уже с прозрачностью.</param>
public sealed record SkyScene(IReadOnlyList<XacPart> Dome, SkySet Set, BitmapSource Day, BitmapSource Night);

/// <summary>
/// Небо изнутри купола игры, слои в том же порядке: цвет, ночная картинка, дневная. Мышь или стрелки поворачивают.
/// Солнца и луны нет, час появления ночной картинки подобран по наблюдению в игре.
/// </summary>
public sealed class SkyView : Border
{
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene), typeof(SkyScene), typeof(SkyView),
        new PropertyMetadata(null, (d, _) => ((SkyView)d).Build()));
    public static readonly DependencyProperty HourProperty = DependencyProperty.Register(nameof(Hour), typeof(double), typeof(SkyView),
        new PropertyMetadata(12.0, (d, _) => ((SkyView)d).ShowHour()));

    const double StartYaw = 0, StartPitch = 14;
    readonly PerspectiveCamera _camera = new() { FieldOfView = 70, Position = default, UpDirection = new(0, 1, 0), NearPlaneDistance = 1, FarPlaneDistance = 20000 };
    readonly LinearGradientBrush _color = new() { MappingMode = BrushMappingMode.Absolute, StartPoint = new(0, 0), EndPoint = new(0, 1) };
    readonly SolidColorBrush _ground = new();
    readonly Viewport3D _view = new();
    ImageBrush? _day, _night;
    System.Windows.Point _last;
    double _yaw = StartYaw, _pitch = StartPitch;

    public SkyView()
    {
        (Focusable, ClipToBounds, Cursor, Background) = (true, true, Cursors.SizeAll, Brushes.Transparent);
        for (int i = 0; i < 3; i++) _color.GradientStops.Add(new(Colors.Black, i / 2.0));
        _view.Camera = _camera;
        Child = _view;
        Aim();
    }

    public SkyScene? Scene { get => (SkyScene?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    /// <summary>Время суток от 0 до 24.</summary>
    public double Hour { get => (double)GetValue(HourProperty); set => SetValue(HourProperty, value); }

    /// <summary>Насколько видна ночная картинка.</summary>
    public static double NightAt(double hour) => hour < 12 ? Math.Clamp((6 - hour) / 2, 0, 1) : Math.Clamp((hour - 20) / 2, 0, 1);

    void Build()
    {
        _view.Children.Clear();
        (_day, _night) = (null, null);
        if (Scene is not { } scene) return;
        var (sky, picture) = (new MeshGeometry3D(), new MeshGeometry3D());
        foreach (var part in scene.Dome)
        {
            int first = picture.Positions.Count;
            for (int i = 0; i < part.Positions.Length; i++)
            {
                // У игры ось Z смотрит от зрителя, у WPF на него
                var p = part.Positions[i];
                picture.Positions.Add(new(p.X, p.Y, -p.Z));
                picture.TextureCoordinates.Add(new(part.Uv[i].X, part.Uv[i].Y));
                sky.Positions.Add(new(p.X * 3, p.Y * 3, -p.Z * 3));
                sky.TextureCoordinates.Add(new(0, Math.Clamp(p.Y / 800, 0, 1))); // высота, на которой у игры кончается переход цвета
            }
            foreach (var n in part.Indices) { picture.TriangleIndices.Add(first + n); sky.TriangleIndices.Add(first + n); }
        }
        var group = new Model3DGroup { Children = { new AmbientLight(Colors.White), Model(sky, _color), Model(picture, _night = Brush(scene.Night)), Model(picture, _day = Brush(scene.Day)), Model(Ground(), _ground) } };
        _view.Children.Add(new ModelVisual3D { Content = group });
        ShowHour();

        static ImageBrush Brush(BitmapSource image)
        {
            var brush = new ImageBrush(image) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new(0, 0, 1, 1), TileMode = TileMode.Tile };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
            return brush;
        }
        static GeometryModel3D Model(MeshGeometry3D mesh, Brush brush) => new(mesh, new DiffuseMaterial(brush)) { BackMaterial = new DiffuseMaterial(brush) };
    }

    /// <summary>Холмы на горизонте: в игре низ неба закрыт примерно на 6 градусов.</summary>
    static MeshGeometry3D Ground()
    {
        var mesh = new MeshGeometry3D();
        const int sides = 90;
        const double far = 700;
        for (int i = 0; i <= sides; i++)
        {
            double turn = i * Math.PI * 2 / sides, height = 5.2 + 0.5 * Math.Sin(turn * 5) + 0.3 * Math.Sin(turn * 11);
            mesh.Positions.Add(new(far * Math.Sin(turn), far * Math.Tan(height * Math.PI / 180), far * Math.Cos(turn)));
            mesh.Positions.Add(new(far * Math.Sin(turn), -far * 3, far * Math.Cos(turn)));
            if (i == sides) break;
            foreach (int n in new[] { 0, 1, 2, 2, 1, 3 }) mesh.TriangleIndices.Add(i * 2 + n);
        }
        return mesh;
    }

    void ShowHour()
    {
        if (Scene is not { } scene || _day == null || _night == null) return;
        var now = scene.Set.At(Hour);
        (_color.GradientStops[0].Color, _color.GradientStops[1].Color, _color.GradientStops[2].Color) = (Shade(now.Low), Shade(now.Mid), Shade(now.High));
        _day.Opacity = Math.Clamp(now.Clouds, 0, 1);
        _night.Opacity = NightAt(Hour);
        _ground.Color = Shade(new Vector3(0.42f, 0.36f, 0.29f) * (float)(1 - 0.65 * NightAt(Hour)));

        static Color Shade(Vector3 c) => Color.FromRgb(Byte(c.X), Byte(c.Y), Byte(c.Z));
        static byte Byte(float v) => (byte)Math.Clamp(v * 255 + 0.5f, 0, 255);
    }

    void Turn(double yaw, double pitch)
    {
        (_yaw, _pitch) = ((_yaw + yaw) % 360, Math.Clamp(_pitch + pitch, -10, 85));
        Aim();
    }

    void Home() { (_yaw, _pitch) = (StartYaw, StartPitch); Aim(); }

    void Aim()
    {
        double yaw = _yaw * Math.PI / 180, pitch = _pitch * Math.PI / 180;
        _camera.LookDirection = new(Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch), -Math.Cos(yaw) * Math.Cos(pitch));
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        Focus();
        if (e.ClickCount == 2) Home();
        _last = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e) => ReleaseMouseCapture();

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var at = e.GetPosition(this);
        double degrees = _camera.FieldOfView / Math.Max(1, ActualWidth); // небо идёт за мышью
        Turn((_last.X - at.X) * degrees, (at.Y - _last.Y) * degrees);
        _last = at;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: Turn(-6, 0); break;
            case Key.Right: Turn(6, 0); break;
            case Key.Up: Turn(0, 4); break;
            case Key.Down: Turn(0, -4); break;
            case Key.Home: Home(); break;
            default: e.Handled = false; break;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => (BorderThickness, BorderBrush) = (new(2), SystemColors.HighlightBrush);
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => BorderThickness = default;
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
