using System.Diagnostics;
using System.Windows;

namespace BookWriter.Views;

public partial class AboutWindow : Window
{
    public AboutWindow() => InitializeComponent();


    private void Portfolio_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://bifyp-portfolio.vercel.app/");

    private void GitHub_Click(object sender, RoutedEventArgs e)
        => OpenLink("https://github.com/Bifyp/BookWriter");

    private void OpenLink(string url)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            LinkError.Visibility = Visibility.Collapsed;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            LinkError.Text = "Couldn't open the browser: " + url;
            LinkError.Visibility = Visibility.Visible;
        }
    }
}
