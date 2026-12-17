using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AiroSharePlay.DynamicIsland;

public enum BrandIconKind
{
    AirDrop,
    QuickShare,
    AirPlay,
    Chromecast,
    MissedCall,
    IPhone,
}

/// <summary>
/// Crisp resolution-independent vector renderer backed by the bundled AirDrop,
/// Quick Share, AirPlay, and Chromecast SVG path geometry.
/// </summary>
public sealed class BrandIcon : Grid
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(BrandIconKind),
        typeof(BrandIcon),
        new PropertyMetadata(BrandIconKind.AirDrop, OnVisualPropChanged));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(BrandIcon),
        new FrameworkPropertyMetadata(
            Brushes.White,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender,
            OnVisualPropChanged));

    public BrandIconKind Kind
    {
        get => (BrandIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    static readonly Geometry AirDropGeometry = BuildGroup(
    [
        "M0,198.4C1.2,139.3,23.2,89.5,67.3,49.8C93.7,26,124.6,10.5,159.6,3.9c62.1-11.6,118,2.6,166.6,42.9c33.7,28,55.4,63.9,65.5,106.6c4.8,20.1,6.3,40.6,4.4,61.2c-4.6,51.6-26.1,94.9-63.9,130.1c-11.2,10.5-23.7,19.3-37.1,26.8c-2,1.1-4,1.4-5.9,0c-1.7-1.3-2.2-3-1.8-5.1c0.4-1.8,1.6-2.8,3.1-3.6c10.7-6,20.8-12.9,30-20.9c33-28.5,54.1-64.1,62.8-106.8c3.4-16.7,4.5-33.6,3.1-50.5c-3.3-41.8-18.6-78.6-46.2-110.2c-26.8-30.7-60.3-50.7-100-59.9c-22.7-5.3-45.7-6.1-68.8-2.8C98,22.6,37.5,75.4,17.1,146.9c-6.6,23-9,46.4-6.2,70.2c7.6,64.3,39.6,112.9,95.4,145.8c0.8,0.5,1.6,0.8,2.3,1.3c2.5,1.5,3.4,4.3,2.1,6.7c-1.3,2.5-4.2,3.3-6.9,1.9c-6.9-3.7-13.6-7.8-20-12.4c-41.3-29.8-67.7-69.6-79.2-119.2C1.5,227.1,0.1,212.8,0,198.4",
        "M373.2,197.4c-1.2,52.3-20.8,96.3-60,131.3c-8.9,8-18.8,14.8-29.2,20.7c-2,1.1-3.9,1.3-5.8-0.1c-1.7-1.2-2.2-2.9-1.9-4.9c0.3-1.9,1.6-2.9,3.1-3.8c9.6-5.4,18.6-11.7,26.9-19c28.1-24.8,46.6-55.4,53.6-92.3c9.7-50.7-1.8-96.6-34.4-136.7c-24.8-30.5-57-49.9-95.8-57.1c-50.4-9.4-96.1,2.1-135.9,34.5c-30.9,25.1-50.1,57.7-57.4,97c-11.2,60.7,11.8,121.4,59.8,159.4c7.2,5.7,14.9,10.8,23,15.3c2.3,1.3,3.2,3.1,2.8,5.4c-0.3,1.9-1.9,3.5-4,3.9c-1.6,0.3-2.9-0.4-4.2-1.1c-26.8-15-48.3-35.5-64.4-61.6c-13.2-21.5-21.6-44.9-24.4-70c-5.7-51.1,8.1-96.6,41.7-135.6C93.5,52,127.2,32.3,167.4,25.7c63.2-10.4,117.2,8.1,160.8,55c22.8,24.5,36.5,53.8,42.4,86.7C372.3,177.3,373.1,187.3,373.2,197.4",
        "M349.4,202.9c-2.1,50.3-26.7,94.1-75.6,123.9c-0.9,0.6-1.8,1.2-3,1.3c-2.4,0.2-4.5-1-5.3-3.3c-0.8-2.2,0.1-4.5,2.2-5.8c3.1-1.9,6.2-3.7,9.2-5.8c32.8-22.7,53.6-53.5,60.3-92.9c7.3-43-3.3-81.6-31.3-115c-21.1-25.2-48-41.2-80.3-47.2c-44-8.2-83.7,2-118.1,30.7c-24.6,20.5-40.4,46.8-46.8,78.3c-8.8,43,0.6,82,27.4,116.7c11.4,14.8,25.6,26.6,42,35.7c2.5,1.4,3.5,3.2,3.1,5.4c-0.3,2.1-1.9,3.7-4.1,4.1c-1.4,0.3-2.7-0.3-3.9-0.9c-30.8-17.4-53.1-42.5-66.5-75.2c-9-21.8-12.3-44.5-10.7-67.9C52.7,120,100.1,64.6,163.8,49.5c77.1-18.2,155.4,26.5,178.8,102.2C347.1,166.3,349.2,181.1,349.4,202.9",
        "M71.5,196.3c0.1-61.7,43.2-114.1,102.5-125.7c67-13.1,132.9,29.5,148.2,95.9c12.5,54.2-11.8,110.4-59.8,138.3c-3,1.7-5.8,1.3-7.4-1.2c-1.6-2.6-0.7-5.4,2.3-7.2c24.4-14.6,41.9-35.1,51.4-61.9c23.8-66.9-16.5-138.8-85.9-153.9c-62.7-13.6-125.4,27-138.8,89.7C73.3,220.6,96,271.3,140.7,297c2.9,1.7,4.1,3.5,3.6,5.8c-0.7,3.6-4.4,5.1-7.8,3.1c-8.7-4.9-16.8-10.7-24.1-17.6c-21.2-19.8-34.2-44.1-39.2-72.7C72,208.9,71.6,202,71.5,196.3",
        "M301.8,194.2c-1.4,38.2-17.8,67.8-50.2,88.4c-3.7,2.3-7.6,0.5-8.2-2.9c-0.4-2.2,0.5-4,3-5.5c7.2-4.3,13.7-9.5,19.5-15.6c15.8-16.7,24.6-36.5,25.8-59.6c2.3-47.5-30.4-88.5-77.2-96.9c-48.6-8.7-96.5,23.5-107,71.7c-8.7,40.1,8.9,80.1,44.3,100.9c2.1,1.2,3.7,2.7,3.6,5.3c-0.2,3.8-4.2,5.7-7.8,3.7c-8-4.5-15.2-10-21.6-16.4c-16.7-16.8-26.8-37.1-29.8-60.6c-6.8-53.3,29.4-103.2,82.5-113.7c53.5-10.6,106.2,22.6,119.8,75.4C300.6,176.8,301.6,185.4,301.8,194.2",
        "M119.2,196.5c-0.4-40.1,26-73,62.3-80.9c44.1-9.6,87.3,19.3,95.2,63.9c5.6,31.5-9,64.1-36.2,80.8c-2.9,1.8-5.8,1.4-7.4-1.1c-1.6-2.5-0.8-5.4,2.2-7.3c17.8-11.6,28.6-27.8,32-48.8c4.6-28.8-10.5-58.2-36.5-71.7c-40.9-21.1-90.1,1.8-100.2,46.7c-6.4,28.6,6.4,58.5,31.5,74c0.6,0.4,1.3,0.8,1.9,1.2c2.3,1.6,2.9,4.4,1.5,6.7c-1.4,2.2-4.2,3-6.6,1.7c-5.4-3-10.3-6.7-14.8-11C127.8,235.1,119.6,215.8,119.2,196.5",
        "M143,194.6c0.1-30.4,20.7-54,48-57.7c29.8-4,57.6,16.3,62.2,46.2c3.5,22.9-4.9,41.4-23.7,54.9c-2.7,2-5.7,1.5-7.4-1c-1.6-2.4-0.8-5.2,1.9-7.2c14.6-10.5,21.3-24.7,19.9-42.6c-1.4-18.7-16.3-35.5-34.8-39.7c-25.8-5.9-50.6,10.3-55.6,36.2c-3.5,17.9,4.7,36.5,20.4,46.7c1.7,1.1,3.1,2.2,3.3,4.4c0.1,1.9-0.6,3.5-2.2,4.5c-1.8,1.1-3.6,1-5.4,0c-6-3.6-11.1-8.2-15.3-13.8C146.8,215.7,143.1,204.4,143,194.6",
        "M198.5,159.3c13.5,0,25.5,8.5,29.9,21.1c4.4,12.6,0.4,26.7-9.8,35c-2.1,1.7-4.3,1.9-6.2,0.6c-1.8-1.1-2.6-3.3-2-5.4c0.3-1.3,1.1-2.1,2.1-2.9c6.9-6,9.4-13.6,7.1-22.3c-2.3-8.9-8.4-14.2-17.3-16c-9.4-1.9-19.3,3.3-23.5,12.2c-4.2,8.8-1.9,19.6,5.5,25.9c0.6,0.5,1.3,1,1.9,1.5c2.3,1.8,2.8,4.6,1.2,6.9c-1.7,2.3-4.5,2.8-7,1c-6.4-4.5-10.6-10.6-12.6-18.1C162.6,178.8,177.8,159.3,198.5,159.3",
        "M205.7,190.7c0,4.1-3.3,7.3-7.5,7.3c-4.1-0.1-7.3-3.4-7.2-7.5c0.1-4,3.4-7.2,7.4-7.2C202.4,183.3,205.7,186.6,205.7,190.7",
    ]);

    static readonly Geometry QuickShareGeometry = BuildGroup(
    [
        "M183.827 110.596 c-3.629 0 -6.738 -2.738 -7.119 -6.405 c-3.466 -33.6 -31.716 -58.936 -65.706 -58.936 c-27.54 0 -51.718 16.758 -61.499 41.657 h43.47 l-3.517 -3.502 a6.312 6.312 0 0 1 0 -8.956 a6.388 6.388 0 0 1 9.004 0 l15.17 15.098 a6.314 6.314 0 0 1 0 8.961 l-15.17 15.098 a6.384 6.384 0 0 1 -8.999 0 a6.315 6.315 0 0 1 0 -8.961 l3.493 -3.475 H40.305 c-2.195 0 -4.589 -1.168 -5.95 -2.885 c-1.363 -1.725 -1.93 -4.34 -1.406 -6.467 C41.801 56.011 73.9 31 111.002 31 c41.361 0 75.736 30.843 79.96 71.737 c0.404 3.914 -2.46 7.418 -6.396 7.82 a8.026 8.026 0 0 1 -0.739 0.039 Z",
        "M37.437 111.354 c3.983 -0.356 7.45 2.46 7.854 6.374 c0.12 1.199 0.276 2.39 0.462 3.565 c5.071 32.131 32.514 55.444 65.249 55.444 c27.551 0 51.737 -16.761 61.51 -41.683 h-43.509 l3.545 3.528 a6.316 6.316 0 0 1 0 8.961 a6.385 6.385 0 0 1 -8.999 0 l-15.174 -15.101 a6.316 6.316 0 0 1 0 -8.961 l15.171 -15.099 a6.39 6.39 0 0 1 9.004 0 a6.313 6.313 0 0 1 0 8.957 l-3.468 3.452 h52.628 c2.195 0 4.593 1.168 5.949 2.885 c1.364 1.725 1.931 4.324 1.407 6.458 C180.225 165.97 148.124 191 111.002 191 c-39.835 0 -73.226 -28.387 -79.401 -67.494 a83.856 83.856 0 0 1 -0.564 -4.34 c-0.4 -3.913 2.468 -7.41 6.4 -7.812 Z",
    ]);

    static readonly Geometry AirPlayGeometry = BuildGroup(
    [
        "M6 17L3 17L3 4L21 4L21 17L18 17",
        "M8.62188 19.0672L11.5008 14.7488C11.7383 14.3926 12.2617 14.3926 12.4992 14.7488L15.3781 19.0672C15.6439 19.4659 15.3581 20 14.8789 20H9.12111C8.64189 20 8.35606 19.4659 8.62188 19.0672Z",
    ]);

    static readonly Geometry ChromecastGeometry = BuildGroup(
    [
        "M 6 6 C 4.897 6 4 6.897 4 8 L 4 12 L 6 12 L 6 8 L 26 8 L 26 24 L 18 24 L 18 26 L 26 26 C 27.103 26 28 25.103 28 24 L 28 8 C 28 6.897 27.103 6 26 6 L 6 6 z M 4 14 L 4 16 C 9.169375 16 13.436179 19.942273 13.949219 24.978516 C 13.983421 25.314265 14 25.655375 14 26 L 16 26 C 16 19.383 10.617 14 4 14 z M 4 18 L 4 20 C 7.309 20 10 22.691 10 26 L 12 26 C 12 21.589 8.411 18 4 18 z M 4 22 L 4 26 L 8 26 C 8 23.791 6.209 22 4 22 z",
    ]);

    // Real missed call mark: bounced arrow above a curved phone handset (24x24).
    static readonly Geometry MissedCallGeometry = BuildGroup(
    [
        "M18.6,3.6 L12,10.2 L8.4,6.6 L11,6.6 L11,4.6 L5,4.6 L5,10.6 L7,10.6 L7,8.0 L12,12.6 L20.0,4.8 Z",
        "M22.01,17.4 C19.3,15.0 15.81,13.6 12,13.6 C8.19,13.6 4.7,15.0 1.99,17.4 C1.57,17.77 1.54,18.42 1.93,18.81 L3.92,20.80 C4.28,21.16 4.86,21.19 5.25,20.87 C6.12,20.15 7.12,19.60 8.21,19.26 C8.67,19.12 9,18.69 9,18.21 L9,16.06 C10,15.80 11,15.66 12,15.66 C13,15.66 14,15.80 15,16.06 L15,18.21 C15,18.69 15.33,19.12 15.79,19.26 C16.88,19.60 17.88,20.15 18.75,20.87 C19.14,21.19 19.72,21.16 20.08,20.80 L22.07,18.81 C22.46,18.42 22.43,17.77 22.01,17.4 Z",
    ]);

    // iPhone Dynamic Island silhouette (24x24 EvenOdd: bezel frame, cutout screen, Dynamic Island pill & home bar).
    static readonly Geometry IPhoneGeometry = BuildIPhoneGeometry();

    static Geometry BuildIPhoneGeometry()
    {
        var grp = new GeometryGroup { FillRule = FillRule.EvenOdd };
        grp.Children.Add(new RectangleGeometry(new Rect(5.75, 1.5, 12.5, 21.0), 2.9, 2.9));
        grp.Children.Add(new RectangleGeometry(new Rect(7.25, 3.0, 9.5, 18.0), 1.65, 1.65));
        grp.Children.Add(new RectangleGeometry(new Rect(9.5, 4.35, 5.0, 1.6), 0.8, 0.8));
        grp.Children.Add(new RectangleGeometry(new Rect(10.15, 18.95, 3.7, 0.75), 0.375, 0.375));
        grp.Freeze();
        return grp;
    }

    static Geometry BuildGroup(IEnumerable<string> paths)
    {
        var grp = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var d in paths)
            grp.Children.Add(Geometry.Parse(d));
        grp.Freeze();
        return grp;
    }

    readonly Viewbox _box;
    readonly Canvas _canvas;
    readonly Path _path;

    public BrandIcon()
    {
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        IsHitTestVisible = false;
        _path = new Path();
        _canvas = new Canvas { Children = { _path } };
        _box = new Viewbox { Stretch = Stretch.Uniform, Child = _canvas };
        Children.Add(_box);
        RebuildPath();
    }

    static void OnVisualPropChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is BrandIcon icon)
            icon.RebuildPath();
    }

    void RebuildPath()
    {
        var brush = Foreground ?? Brushes.White;
        Canvas.SetLeft(_path, 0);
        Canvas.SetTop(_path, 0);
        switch (Kind)
        {
            case BrandIconKind.AirDrop:
                _canvas.Width = 397;
                _canvas.Height = 373.4;
                _path.Data = AirDropGeometry;
                _path.Fill = brush;
                _path.Stroke = null;
                _path.StrokeThickness = 0;
                break;

            case BrandIconKind.QuickShare:
                // Crop outer circle padding slightly so arrow mark matches AirDrop/AirPlay/Chromecast visual weight.
                _canvas.Width = 192;
                _canvas.Height = 192;
                Canvas.SetLeft(_path, -15);
                Canvas.SetTop(_path, -15);
                _path.Data = QuickShareGeometry;
                _path.Fill = brush;
                _path.Stroke = null;
                _path.StrokeThickness = 0;
                break;

            case BrandIconKind.AirPlay:
                _canvas.Width = 24;
                _canvas.Height = 24;
                _path.Data = AirPlayGeometry;
                _path.Fill = null;
                _path.Stroke = brush;
                _path.StrokeThickness = 1.65;
                _path.StrokeStartLineCap = PenLineCap.Round;
                _path.StrokeEndLineCap = PenLineCap.Round;
                _path.StrokeLineJoin = PenLineJoin.Round;
                break;

            case BrandIconKind.Chromecast:
                _canvas.Width = 32;
                _canvas.Height = 32;
                _path.Data = ChromecastGeometry;
                _path.Fill = brush;
                _path.Stroke = null;
                _path.StrokeThickness = 0;
                break;

            case BrandIconKind.MissedCall:
                _canvas.Width = 24;
                _canvas.Height = 24;
                _path.Data = MissedCallGeometry;
                _path.Fill = brush;
                _path.Stroke = null;
                _path.StrokeThickness = 0;
                break;

            case BrandIconKind.IPhone:
                _canvas.Width = 24;
                _canvas.Height = 24;
                _path.Data = IPhoneGeometry;
                _path.Fill = brush;
                _path.Stroke = null;
                _path.StrokeThickness = 0;
                break;
        }
    }
}
