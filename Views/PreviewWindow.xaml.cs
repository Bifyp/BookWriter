using BookWriter.Models;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BookWriter.Views
{
    public partial class PreviewWindow : Window
    {
        private static readonly Brush Ink = CreateBrush(0x20, 0x2A, 0x35);
        private static readonly Brush MutedInk = CreateBrush(0x54, 0x60, 0x6C);
        private static readonly Brush AccentInk = CreateBrush(0x13, 0x60, 0x59);
        private static readonly FontFamily ReadingFont = new("Georgia");
        private static readonly FontFamily InterfaceFont = new("Segoe UI");
        private readonly List<PreviewSection> _sections = new();
        private int _selectedSection = -1;

        private sealed record PreviewSection(string Title, Func<FlowDocument> Render);

        public PreviewWindow(Book book)
        {
            InitializeComponent();
            var chapters = book.Chapters.OrderBy(chapter => chapter.Order).ToArray();
            BookTitleText.Text = book.Title;
            Title = $"Предпросмотр книги · {book.Title}";

            _sections.Add(new("Передняя обложка", () => BuildCover(book, isFront: true)));
            _sections.Add(new("Титульный лист", () => BuildTitlePage(book)));
            _sections.Add(new("Оглавление", () => BuildContents(chapters)));
            foreach (var chapter in chapters)
                _sections.Add(new(DisplayTitle(chapter), () => BuildChapter(chapter)));
            _sections.Add(new("Задняя обложка", () => BuildCover(book, isFront: false)));

            SectionList.ItemsSource = _sections.Select(section => section.Title).ToArray();
            ShowSection(0);
        }

        private void ShowSection(int index)
        {
            if (index < 0 || index >= _sections.Count || index == _selectedSection) return;
            _selectedSection = index;
            PageViewer.Document = _sections[index].Render();
            PageInfo.Text = $"Раздел {index + 1} из {_sections.Count}";
            PrevBtn.IsEnabled = index > 0;
            NextBtn.IsEnabled = index < _sections.Count - 1;

            if (SectionList.SelectedIndex != index)
                SectionList.SelectedIndex = index;
            if (SectionList.SelectedItem is { } selectedItem)
                SectionList.ScrollIntoView(selectedItem);

            // The page owns a single ScrollViewer. Reset it after the new document is laid out.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_selectedSection == index)
                    FindVisualDescendant<ScrollViewer>(PageViewer)?.ScrollToHome();
            }));
        }

        private static T? FindVisualDescendant<T>(DependencyObject source) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(source); i++)
            {
                var child = VisualTreeHelper.GetChild(source, i);
                if (child is T result) return result;
                if (FindVisualDescendant<T>(child) is { } descendant) return descendant;
            }
            return null;
        }

        private static FlowDocument NewPage() => new()
        {
            Background = Brushes.Transparent,
            Foreground = Ink,
            FontFamily = ReadingFont,
            FontSize = 16,
            PagePadding = new Thickness(44, 37, 44, 44)
        };

        private static FlowDocument BuildChapter(Chapter chapter)
        {
            var page = NewPage();
            bool loaded = false;
            if (!string.IsNullOrWhiteSpace(chapter.RtfContent))
            {
                try
                {
                    using var bytes = new MemoryStream(Convert.FromBase64String(chapter.RtfContent));
                    var range = new TextRange(page.ContentStart, page.ContentEnd);
                    range.Load(bytes, DataFormats.Rtf);
                    loaded = HasVisibleContent(page, range.Text);
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
                {
                    // Older or damaged projects should still be navigable.
                    page = NewPage();
                }
            }

            // New unsaved chapters can have a live document but no serialized RTF yet.
            // Copy via RTF instead of moving elements out of the editor document.
            if (!loaded && chapter.Document is { } live)
            {
                try
                {
                    using var buffer = new MemoryStream();
                    new TextRange(live.ContentStart, live.ContentEnd).Save(buffer, DataFormats.Rtf);
                    buffer.Position = 0;
                    var copy = NewPage();
                    var range = new TextRange(copy.ContentStart, copy.ContentEnd);
                    range.Load(buffer, DataFormats.Rtf);
                    if (HasVisibleContent(copy, range.Text))
                    {
                        page = copy;
                        loaded = true;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.COMException)
                {
                    // Show an empty-state message rather than abandoning the entire preview.
                }
            }

            if (loaded)
            {
                // Dark editor theme colors are serialized into some RTF files. Reset colors
                // for this paper preview without changing lists, formatting or the source RTF.
                foreach (var block in page.Blocks)
                    NormalizePaperColors(block);
            }
            else
            {
                page.Blocks.Clear();
                var note = string.IsNullOrWhiteSpace(chapter.RtfContent)
                    ? "Текста в этой главе пока нет."
                    : "Не удалось показать текст этой главы.";
                var placeholder = Line(note, 15, MutedInk);
                placeholder.FontStyle = FontStyles.Italic;
                page.Blocks.Add(placeholder);
            }

            var heading = Line(DisplayTitle(chapter), 29, Ink, weight: FontWeights.SemiBold);
            heading.Margin = new Thickness(0, 0, 0, 25);
            if (page.Blocks.FirstBlock is { } firstBlock)
                page.Blocks.InsertBefore(firstBlock, heading);
            else
                page.Blocks.Add(heading);
            return page;
        }

        private static bool HasVisibleContent(FlowDocument document, string text)
            => !string.IsNullOrWhiteSpace(text) || document.Blocks.Any(ContainsEmbeddedContent);

        private static bool ContainsEmbeddedContent(DependencyObject node)
            => node is BlockUIContainer or InlineUIContainer
                || LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>().Any(ContainsEmbeddedContent);

        private static void NormalizePaperColors(DependencyObject node)
        {
            if (node is TextElement text)
            {
                text.ClearValue(TextElement.ForegroundProperty);
                text.ClearValue(TextElement.BackgroundProperty);
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                NormalizePaperColors(child);
        }

        private static FlowDocument BuildTitlePage(Book book)
        {
            var page = NewPage();
            var title = Line(book.Title, 36, Ink, TextAlignment.Center, FontWeights.SemiBold);
            title.Margin = new Thickness(0, 55, 0, 18);
            page.Blocks.Add(title);
            if (!string.IsNullOrWhiteSpace(book.Author))
                page.Blocks.Add(Line(book.Author, 21, AccentInk, TextAlignment.Center));
            if (!string.IsNullOrWhiteSpace(book.Description))
            {
                var description = Line(book.Description, 17, MutedInk, TextAlignment.Center);
                description.Margin = new Thickness(10, 30, 10, 20);
                page.Blocks.Add(description);
            }
            string publication = string.IsNullOrWhiteSpace(book.Publisher)
                ? book.CreatedDate.Year.ToString()
                : $"{book.Publisher} · {book.CreatedDate.Year}";
            var imprint = Line(publication, 14, MutedInk, TextAlignment.Center);
            imprint.Margin = new Thickness(0, 32, 0, 0);
            page.Blocks.Add(imprint);
            return page;
        }

        private FlowDocument BuildContents(IReadOnlyList<Chapter> chapters)
        {
            var page = NewPage();
            page.Blocks.Add(Line("Оглавление", 30, Ink, weight: FontWeights.SemiBold));
            if (chapters.Count == 0)
                page.Blocks.Add(Line("В этой книге пока нет глав.", 16, MutedInk));

            for (int i = 0; i < chapters.Count; i++)
            {
                var sectionIndex = i + 3;
                var link = new Hyperlink(new Run($"{i + 1:00}   {DisplayTitle(chapters[i])}"))
                {
                    Foreground = AccentInk,
                    FontSize = 17,
                    Cursor = Cursors.Hand
                };
                link.Click += (_, _) => ShowSection(sectionIndex);
                page.Blocks.Add(new Paragraph(link) { Margin = new Thickness(0, 4, 0, 9) });
            }
            return page;
        }

        private static FlowDocument BuildCover(Book book, bool isFront)
        {
            var page = NewPage();
            var picture = TryLoadCover(book.Cover, isFront);
            if (picture is not null)
            {
                var illustration = new Image
                {
                    Source = picture,
                    MaxWidth = 315,
                    MaxHeight = 425,
                    Stretch = Stretch.Uniform
                };
                page.Blocks.Add(new Paragraph(new InlineUIContainer(illustration))
                {
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 18)
                });
                page.Blocks.Add(Line(book.Title, 24, Ink, TextAlignment.Center, FontWeights.SemiBold));
                return page;
            }

            var card = new Border
            {
                Width = 260,
                MinHeight = 300,
                Padding = new Thickness(20, 34, 20, 34),
                CornerRadius = new CornerRadius(8),
                Background = new LinearGradientBrush(Color.FromRgb(19, 53, 65), Color.FromRgb(14, 23, 38), 130),
                BorderBrush = CreateBrush(0x42, 0x80, 0x7F),
                BorderThickness = new Thickness(1)
            };
            var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock
            {
                Text = isFront ? "ПЕРЕДНЯЯ ОБЛОЖКА" : "ЗАДНЯЯ ОБЛОЖКА",
                Foreground = CreateBrush(0x8B, 0xDE, 0xD4),
                FontFamily = InterfaceFont, FontSize = 11, FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 0, 0, 17)
            });
            content.Children.Add(new TextBlock
            {
                Text = book.Title, Foreground = Brushes.White,
                FontSize = 28, FontFamily = ReadingFont, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center
            });
            var note = isFront ? book.Author : book.Description;
            if (!string.IsNullOrWhiteSpace(note))
                content.Children.Add(new TextBlock
                {
                    Text = note, Foreground = CreateBrush(0xCF, 0xE5, 0xE7),
                    FontSize = 15, FontFamily = ReadingFont, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 16, 0, 0)
                });
            card.Child = content;
            page.Blocks.Add(new Paragraph(new InlineUIContainer(card)) { TextAlignment = TextAlignment.Center });
            return page;
        }

        private static BitmapImage? TryLoadCover(Cover cover, bool isFront)
        {
            try
            {
                var bytes = isFront ? cover.GetFrontCoverBytes() : cover.GetBackCoverBytes();
                if (bytes is null || bytes.Length == 0) return null;
                using var stream = new MemoryStream(bytes, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 700;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or FormatException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private static Paragraph Line(string text, double size, Brush color,
            TextAlignment alignment = TextAlignment.Left, FontWeight? weight = null)
            => new(new Run(text))
            {
                FontSize = size, Foreground = color, TextAlignment = alignment,
                FontWeight = weight ?? FontWeights.Normal, Margin = new Thickness(0, 0, 0, 14)
            };

        private static SolidColorBrush CreateBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        private static string DisplayTitle(Chapter chapter)
            => string.IsNullOrWhiteSpace(chapter.Title) ? "Глава без названия" : chapter.Title;

        private void SetZoom(double zoom)
        {
            PageViewer.Zoom = Math.Clamp(zoom, PageViewer.MinZoom, PageViewer.MaxZoom);
            ZoomLabel.Content = $"{PageViewer.Zoom:0}%";
        }

        private void SectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
            => ShowSection(SectionList.SelectedIndex);
        private void PrevPage_Click(object sender, RoutedEventArgs e) => ShowSection(_selectedSection - 1);
        private void NextPage_Click(object sender, RoutedEventArgs e) => ShowSection(_selectedSection + 1);
        private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(PageViewer.Zoom - PageViewer.ZoomIncrement);
        private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(PageViewer.Zoom + PageViewer.ZoomIncrement);
        private void ResetZoom_Click(object sender, RoutedEventArgs e) => SetZoom(100);
        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
                Close();
            else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Left)
                ShowSection(_selectedSection - 1);
            else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Right)
                ShowSection(_selectedSection + 1);
            else
                return;

            e.Handled = true;
        }
    }
}
