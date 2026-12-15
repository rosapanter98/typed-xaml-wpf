using System;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TypedXaml.DesignerSmoke;

public sealed class DesignerSampleModel : INotifyPropertyChanged, INotifyDataErrorInfo
{
    public const string InitialTitle = "Title from d:DataContext";
    public const string UpdatedTitle = "Updated by the design model";
    private string editorTitle = InitialTitle;

    public string EditorTitle
    {
        get => editorTitle;
        set
        {
            if (editorTitle == value) return;
            editorTitle = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditorTitle)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int ValidationAccesses { get; private set; }

    public bool HasErrors
    {
        get { ValidationAccesses++; return false; }
    }

    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged
    {
        add { ValidationAccesses++; }
        remove { ValidationAccesses++; }
    }

    public IEnumerable GetErrors(string? propertyName)
    {
        ValidationAccesses++;
        return Array.Empty<string>();
    }
}

public sealed class ProbeStamp : TextBlock
{
    private static readonly string? FixtureDirectory = typeof(ProbeStamp).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(attribute => attribute.Key == "TypedXamlDesignerFixtureDirectory")?.Value;

    public string CaseName { get; set; } = "";
    private bool previewUpdateScheduled;

    static ProbeStamp()
    {
        TextProperty.OverrideMetadata(typeof(ProbeStamp), new FrameworkPropertyMetadata("",
            (owner, _) => ((ProbeStamp)owner).ScheduleRecord()));
    }

    public ProbeStamp()
    {
        Loaded += (_, _) => ScheduleRecord();
        DataContextChanged += (_, _) => ScheduleRecord();
    }

    private void ScheduleRecord()
    {
        if (IsLoaded && DesignerProperties.GetIsInDesignMode(this))
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Record));
    }

    private void Record()
    {
        var isInDesignMode = DesignerProperties.GetIsInDesignMode(this);
        if (!IsLoaded || !isInDesignMode || FixtureDirectory is null ||
            CaseName is not ("Stock" or "WithData" or "WithoutData" or "Legacy"))
            return;

        var run = Path.GetFullPath(Path.Combine(FixtureDirectory, "..", "designer", CaseName));
        if (!Directory.Exists(run)) return;

        using var process = Process.GetCurrentProcess();
        var preview = Path.Combine(run, "tmp", $"preview-{Guid.NewGuid():N}.png");
        string? captureHash = null;
        string? captureError = null;
        try
        {
            captureHash = Capture(preview);
        }
        catch (Exception error)
        {
            captureError = $"{error.GetType().Name}: {error.Message}";
        }

        var line = JsonSerializer.Serialize(new
        {
            Case = CaseName, Text, ModelType = DataContext?.GetType().FullName,
            ModelTitle = (DataContext as DesignerSampleModel)?.EditorTitle,
            ValidationAccesses = (DataContext as DesignerSampleModel)?.ValidationAccesses,
            BindingMode = BindingOperations.GetBinding(this, TextProperty)?.Mode.ToString(), IsLoaded, IsInDesignMode = isInDesignMode,
            ProcessId = process.Id, ProcessName = process.ProcessName,
            Capture = captureHash is null ? null : preview, CaptureSHA256 = captureHash, CaptureError = captureError
        });
        try
        {
            using var stream = new FileStream(Path.Combine(run, "design-events.jsonl"), FileMode.Append,
                FileAccess.Write, FileShare.ReadWrite);
            using var log = new StreamWriter(stream);
            log.WriteLine(line);
            if (CaseName == "WithData" && !previewUpdateScheduled &&
                Text == DesignerSampleModel.InitialTitle && DataContext is DesignerSampleModel { EditorTitle: DesignerSampleModel.InitialTitle } model)
            {
                previewUpdateScheduled = true;
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => model.EditorTitle = DesignerSampleModel.UpdatedTitle));
            }
        }
        catch (IOException)
        {
            // A following load or property-change observation can publish the receipt.
        }
    }

    private string Capture(string preview)
    {
        DependencyObject? element = this;
        while (element is not null && element is not UserControl)
            element = VisualTreeHelper.GetParent(element);

        if (element is not UserControl view || view.ActualWidth < 100 || view.ActualHeight < 40)
            throw new InvalidOperationException("The loaded Designer root has no capturable size.");

        var width = (int)Math.Ceiling(view.ActualWidth);
        var height = (int)Math.Ceiling(view.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        if (!HasExpectedPixels(bitmap, view, out var pixels))
        {
            var surface = PresentationSource.FromVisual(view)?.GetType().Name ?? "none";
            throw new InvalidOperationException(
                $"The live Designer surface for {CaseName} did not render the expected pixels ({pixels}). " +
                $"RootVisible={view.IsVisible}, RootOpacity={view.Opacity}, PresentationSource={surface}, Tier={RenderCapability.Tier >> 16}.");
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var temporary = preview + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            encoder.Save(stream);
        string hash;
        using (var stream = File.OpenRead(temporary))
            hash = Convert.ToHexString(SHA256.HashData(stream));
        File.Move(temporary, preview, overwrite: true);
        return hash;
    }

    private bool HasExpectedPixels(BitmapSource bitmap, UserControl view, out string summary)
    {
        var stride = checked(bitmap.PixelWidth * 4);
        var pixels = new byte[checked(stride * bitmap.PixelHeight)];
        bitmap.CopyPixels(pixels, stride, 0);

        var ink = Rect.Empty;
        if (CaseName != "WithoutData")
        {
            var bounds = VisualTreeHelper.GetDescendantBounds(this);
            if (!bounds.IsEmpty)
            {
                ink = TransformToAncestor(view).TransformBounds(bounds);
                // The bitmap uses 96 DPI. Allow two device-independent pixels for antialiasing at glyph edges.
                ink.Inflate(2, 2);
            }
        }

        var light = 0;
        var darkText = 0;
        var unexpectedBackground = 0;
        var transparentPixels = 0;
        var opaquePixels = 0;
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var alpha = pixels[offset + 3];
            if (alpha == 0) transparentPixels++;
            var opaque = alpha == 255;
            if (opaque) opaquePixels++;
            var isLight = opaque && pixels[offset] >= 240 && pixels[offset + 1] >= 240 && pixels[offset + 2] >= 240;
            if (isLight)
            {
                light++;
                continue;
            }

            var pixel = offset / 4;
            if (!ink.Contains(pixel % bitmap.PixelWidth + 0.5, pixel / bitmap.PixelWidth + 0.5))
                unexpectedBackground++;
            else if (opaque && pixels[offset] <= 96 && pixels[offset + 1] <= 96 && pixels[offset + 2] <= 96)
                darkText++;
        }

        var total = pixels.Length / 4;
        summary = $"light={light}, darkText={darkText}, unexpectedBackground={unexpectedBackground}, " +
            $"transparent={transparentPixels}, opaque={opaquePixels}, total={total}, ink={ink}";
        return unexpectedBackground == 0 && light >= total * 0.90 &&
            (CaseName == "WithoutData" || darkText >= 16);
    }
}

public partial class Stock : UserControl { public Stock() => InitializeComponent(); }
public partial class WithData : UserControl { public WithData() => InitializeComponent(); }
public partial class WithoutData : UserControl { public WithoutData() => InitializeComponent(); }
public partial class Legacy : UserControl { public Legacy() => InitializeComponent(); }
