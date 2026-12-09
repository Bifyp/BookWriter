using BookWriter.Models;
using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BookWriter.Views
{
    public partial class CoverEditorWindow : Window
    {
        private const int MaxFileBytes = 20_000_000;
        private const int MaxImportEdge = 12_000;
        private const long MaxImportPixels = 64_000_000;
        private const int MaxStoredEdge = 2400;
        private const string FormatHint = "JPG, PNG or BMP · up to 20 MB";
        private static readonly Brush ErrorBrush = CreateBrush("#FFAFAD");
        private static readonly Brush DetailBrush = CreateBrush("#A5B9CF");

        private readonly Book _book;
        private readonly CoverDraft _front = new();
        private readonly CoverDraft _back = new();

        private sealed class CoverDraft
        {
            public bool HasImage { get; set; }
            public bool Changed { get; set; }
            public byte[]? PendingJpeg { get; set; }
            public BitmapSource? Preview { get; set; }
            public string? Detail { get; set; }
        }

        public CoverEditorWindow(Book book)
        {
            _book = book;
            InitializeComponent();

            RestorePreview(true, book.Cover.FrontCoverBase64, book.Cover.FrontCoverPath);
            RestorePreview(false, book.Cover.BackCoverBase64, book.Cover.BackCoverPath);
            RefreshButtons();
        }

        private CoverDraft Draft(bool front) => front ? _front : _back;

        private void RestorePreview(bool front, string? base64, string? oldPath)
        {
            var draft = Draft(front);
            draft.HasImage = !string.IsNullOrEmpty(base64) || !string.IsNullOrEmpty(oldPath);
            if (!draft.HasImage)
            {
                UpdatePanel(front);
                return;
            }

            try
            {
                byte[] bytes;
                if (!string.IsNullOrEmpty(base64))
                {
                    if (base64.Length > ((MaxFileBytes + 2) / 3) * 4)
                        throw new InvalidDataException("This existing cover is too large to preview.");
                    bytes = Convert.FromBase64String(base64);
                }
                else
                {
                    bytes = ReadBoundedImage(oldPath!);
                }

                draft.Preview = DecodeImage(bytes, 560);
                draft.Detail = "Current cover";
                UpdatePanel(front);
            }
            catch (Exception ex) when (IsImageError(ex))
            {
                UpdatePanel(front, "Could not preview the saved cover. Replace or remove it.");
            }
        }

        private void Choose_Click(object sender, RoutedEventArgs e)
        {
            var front = IsFront(sender);
            var dialog = new OpenFileDialog
            {
                Title = front ? "Choose a front cover photo" : "Choose a back cover photo",
                Filter = "Supported images (*.jpg, *.jpeg, *.png, *.bmp)|*.jpg;*.jpeg;*.png;*.bmp",
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(this) == true)
                ImportPhoto(front, dialog.FileName);
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            var front = IsFront(sender);
            var draft = Draft(front);
            draft.HasImage = false;
            draft.Changed = true;
            draft.PendingJpeg = null;
            draft.Preview = null;
            draft.Detail = "Cover removed. Apply to keep the change.";
            UpdatePanel(front);
            RefreshButtons();
        }

        private void Cover_DragOver(object sender, DragEventArgs e)
        {
            var zone = (Border)sender;
            var canDrop = (e.AllowedEffects & DragDropEffects.Copy) != 0
                          && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
            if (canDrop)
                zone.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            else
                zone.ClearValue(Border.BorderBrushProperty);
            e.Handled = true;
        }

        private void Cover_DragLeave(object sender, DragEventArgs e)
            => ((Border)sender).ClearValue(Border.BorderBrushProperty);

        private void Cover_Drop(object sender, DragEventArgs e)
        {
            ((Border)sender).ClearValue(Border.BorderBrushProperty);
            e.Handled = true;
            var front = IsFront(sender);
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths)
                ImportPhoto(front, paths[0]);
            else
                UpdatePanel(front, "Drop one JPG, PNG or BMP file at a time.");
        }

        private void ImportPhoto(bool front, string path)
        {
            try
            {
                var bytes = ReadBoundedImage(path);
                if (!HasSupportedHeader(bytes))
                    throw new InvalidDataException("Choose a JPG, PNG or BMP image.");

                // Standardize to JPEG: PDF and the existing EPUB cover manifest both accept it.
                var prepared = DecodeImage(bytes, MaxStoredEdge);
                var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                var jpegPixels = new FormatConvertedBitmap(prepared, PixelFormats.Bgr24, null, 0);
                encoder.Frames.Add(BitmapFrame.Create(jpegPixels));
                using var output = new MemoryStream();
                encoder.Save(output);

                var draft = Draft(front);
                draft.Preview = prepared;
                draft.PendingJpeg = output.ToArray();
                draft.HasImage = true;
                draft.Changed = true;
                draft.Detail = $"{prepared.PixelWidth} × {prepared.PixelHeight}  ·  {Path.GetFileName(path)}";
                UpdatePanel(front);
                RefreshButtons();
            }
            catch (Exception ex) when (IsImageError(ex))
            {
                UpdatePanel(front, ex is InvalidDataException ? ex.Message
                    : "Could not open this photo. Check the file or try another image.");
            }
        }

        private static byte[] ReadBoundedImage(string path)
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > MaxFileBytes)
                throw new InvalidDataException("Choose a non-empty image up to 20 MB.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private static bool HasSupportedHeader(byte[] bytes) =>
            bytes is [0xFF, 0xD8, 0xFF, ..] or [0x42, 0x4D, ..]
                  or [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..];

        private static BitmapSource DecodeImage(byte[] bytes, int maxEdge)
        {
            using var header = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(header, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
            var frame = decoder.Frames[0];
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            if (width <= 0 || height <= 0 || width > MaxImportEdge || height > MaxImportEdge
                || (long)width * height > MaxImportPixels)
                throw new InvalidDataException("Image dimensions are too large. Resize the photo first.");

            var orientation = GetOrientation(frame);
            using var payload = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = payload;
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width >= height)
                image.DecodePixelWidth = Math.Min(width, maxEdge);
            else
                image.DecodePixelHeight = Math.Min(height, maxEdge);
            image.EndInit();

            // Apply EXIF orientation, flatten transparency on white paper, and strip metadata.
            width = image.PixelWidth;
            height = image.PixelHeight;
            var size = orientation >= 5 ? new Size(height, width) : new Size(width, height);
            var matrix = orientation switch
            {
                2 => new Matrix(-1, 0, 0, 1, width, 0),
                3 => new Matrix(-1, 0, 0, -1, width, height),
                4 => new Matrix(1, 0, 0, -1, 0, height),
                5 => new Matrix(0, 1, 1, 0, 0, 0),
                6 => new Matrix(0, 1, -1, 0, height, 0),
                7 => new Matrix(0, -1, -1, 0, height, width),
                8 => new Matrix(0, -1, 1, 0, 0, width),
                _ => Matrix.Identity
            };

            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.White, null, new Rect(size));
                drawing.PushTransform(new MatrixTransform(matrix));
                drawing.DrawImage(image, new Rect(0, 0, width, height));
                drawing.Pop();
            }

            var result = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            result.Render(visual);
            result.Freeze();
            return result;
        }

        private static int GetOrientation(BitmapFrame frame)
        {
            try
            {
                if (frame.Metadata is BitmapMetadata meta &&
                    meta.GetQuery("/app1/ifd/{ushort=274}") is ushort value && value is >= 1 and <= 8)
                    return value;
            }
            catch (Exception ex) when (IsImageError(ex)) { /* Metadata is optional. */ }
            return 1;
        }

        private void UpdatePanel(bool front, string? error = null)
        {
            var draft = Draft(front);
            var image = front ? FrontImage : BackImage;
            var placeholder = front ? FrontEmpty : BackEmpty;
            var status = front ? FrontStatus : BackStatus;
            image.Source = draft.Preview;
            placeholder.Visibility = draft.Preview == null ? Visibility.Visible : Visibility.Collapsed;
            status.Text = error ?? draft.Detail ?? FormatHint;
            status.Foreground = error == null ? DetailBrush : ErrorBrush;
            status.ToolTip = status.Text;
        }

        private void RefreshButtons()
        {
            FrontRemove.IsEnabled = _front.HasImage;
            BackRemove.IsEnabled = _back.HasImage;
            FrontPick.Content = _front.HasImage ? "Replace photo…" : "Choose photo…";
            BackPick.Content = _back.HasImage ? "Replace photo…" : "Choose photo…";
            ApplyButton.IsEnabled = _front.Changed || _back.Changed;
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            // Do not touch the live book while the cover dialog is open.
            var cover = _book.Cover;
            if (_front.Changed)
            {
                cover.FrontCoverPath = null;
                cover.FrontCoverBase64 = _front.PendingJpeg is { } front ? Convert.ToBase64String(front) : null;
                cover.FrontMimeType = "image/jpeg";
            }
            if (_back.Changed)
            {
                cover.BackCoverPath = null;
                cover.BackCoverBase64 = _back.PendingJpeg is { } back ? Convert.ToBase64String(back) : null;
                cover.BackMimeType = "image/jpeg";
            }
            DialogResult = true;
        }

        private static bool IsFront(object sender) => (sender as FrameworkElement)?.Tag as string == "Front";

        private static Brush CreateBrush(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        private static bool IsImageError(Exception ex) =>
            ex is InvalidDataException || ex is IOException or UnauthorizedAccessException or FormatException
                or ArgumentException or NotSupportedException or InvalidOperationException or COMException;
    }
}
