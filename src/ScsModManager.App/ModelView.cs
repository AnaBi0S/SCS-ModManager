using System.Numerics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScsModManager.App;

/// <summary>Окошко с моделью. Мышь или стрелки поворачивают, колесо приближает, правая кнопка сдвигает, двойной щелчок сбрасывает.</summary>
public sealed class ModelView : FrameworkElement
{
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene), typeof(ModelScene), typeof(ModelView),
        new PropertyMetadata(null, (d, e) => ((ModelView)d).SceneChanged((ModelScene?)e.OldValue)));
    public static readonly DependencyProperty IsNightProperty = DependencyProperty.Register(nameof(IsNight), typeof(bool), typeof(ModelView),
        new PropertyMetadata(false, (d, _) => ((ModelView)d).Redraw()));

    const int MaxSide = 1600;
    BitmapSource? _image;
    ModelCamera _camera = ModelCamera.Start;
    System.Windows.Point _last;
    bool _dirty;

    public ModelView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
    }

    public ModelScene? Scene { get => (ModelScene?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public bool IsNight { get => (bool)GetValue(IsNightProperty); set => SetValue(IsNightProperty, value); }
    public ModelCamera Camera { get => _camera; set { _camera = value; Redraw(); } }
    /// <summary>Идёт рисование, картинка ещё не последняя.</summary>
    public bool IsDrawing { get; private set; }

    void SceneChanged(ModelScene? old)
    {
        if (Scene?.Key != old?.Key) _camera = ModelCamera.Start;
        Redraw();
    }

    async void Redraw()
    {
        _dirty = true;
        if (IsDrawing) return;
        IsDrawing = true;
        try
        {
            // Сначала быстро, а когда движение закончилось, начисто
            for (bool fine = false; _dirty || fine;)
            {
                if (_dirty) fine = false;
                _dirty = false;
                var (scene, camera, night) = (Scene, _camera, IsNight);
                var dpi = VisualTreeHelper.GetDpi(this);
                double scale = Math.Min(1, MaxSide / Math.Max(1, Math.Max(ActualWidth * dpi.DpiScaleX, ActualHeight * dpi.DpiScaleY)));
                int width = (int)(ActualWidth * dpi.DpiScaleX * scale), height = (int)(ActualHeight * dpi.DpiScaleY * scale);
                bool now = fine;
                _image = scene == null || width < 8 || height < 8 ? null : await Task.Run(() => ModelRenderer.Render(scene, camera, width, height, night, now).ToImage());
                InvalidateVisual();
                fine = !now && _image != null;
            }
        }
        finally { IsDrawing = false; }
    }

    protected override void OnRender(DrawingContext context)
    {
        var all = new Rect(RenderSize);
        context.DrawRectangle(Brushes.Transparent, null, all); // чтобы мышь ловилась и без картинки
        if (_image != null) context.DrawImage(_image, all);
        if (IsKeyboardFocused) context.DrawRectangle(null, new Pen(SystemColors.HighlightBrush, 2), Rect.Inflate(all, -1, -1));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Redraw();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Left) Camera = ModelCamera.Start;
        _last = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released) ReleaseMouseCapture();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var at = e.GetPosition(this);
        var move = at - _last;
        _last = at;
        if (e.LeftButton == MouseButtonState.Pressed) Turn((float)move.X * 0.01f, (float)move.Y * 0.01f);
        else
        {
            float side = (float)Math.Max(1, Math.Min(ActualWidth, ActualHeight));
            Camera = _camera with { Pan = Vector2.Clamp(_camera.Pan + new Vector2((float)move.X, (float)move.Y) / side, new(-4), new(4)) };
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        Zoom(MathF.Pow(1.15f, e.Delta / 120f));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        const float step = 0.12f;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: Turn(-step, 0); break;
            case Key.Right: Turn(step, 0); break;
            case Key.Up: Turn(0, step); break;
            case Key.Down: Turn(0, -step); break;
            case Key.Add or Key.OemPlus: Zoom(1.15f); break;
            case Key.Subtract or Key.OemMinus: Zoom(1 / 1.15f); break;
            case Key.Home: Camera = ModelCamera.Start; break;
            default: e.Handled = false; break;
        }
    }

    void Turn(float yaw, float pitch) => Camera = _camera with { Yaw = _camera.Yaw + yaw, Pitch = Math.Clamp(_camera.Pitch + pitch, -0.1f, 1.5f) };

    void Zoom(float times)
    {
        float zoom = Math.Clamp(_camera.Zoom * times, 0.5f, 12);
        Camera = _camera with { Zoom = zoom, Pan = _camera.Pan * (zoom / _camera.Zoom) };
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
