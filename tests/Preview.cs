using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Itrf;

class Preview
{
    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
    }

    static void Render(App app, string file)
    {
        var content = (FrameworkElement)app.Window.Content;
        content.Width = 568 - content.Margin.Left - content.Margin.Right;
        content.Measure(new Size(568, Double.PositiveInfinity));
        var size = new Size(568, content.DesiredSize.Height);
        content.Arrange(new Rect(size));
        content.UpdateLayout();
        var result = new RenderTargetBitmap(568, (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var ctx = background.RenderOpen())
        {
            ctx.DrawRectangle(app.Window.Background, null, new Rect(size));
            ctx.DrawRectangle(new VisualBrush(content), null, new Rect(content.Margin.Left, content.Margin.Top,
                content.ActualWidth, content.ActualHeight));
        }
        result.Render(background);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(result));
        using (var stream = File.Create("build/" + file + ".png")) png.Save(stream);
    }

    [STAThread]
    static int Main()
    {
        try
        {
            new Application();
            string copied = null;
            var app = new App(Directory.GetCurrentDirectory(), text => copied = text);
            var date = app.Find<TextBox>("Date");
            var search = app.Find<TextBox>("Search");
            var x = app.Find<TextBlock>("X");
            var copy = app.Find<Button>("CopyX");
            date.Text = "16.12.2026";
            Render(app, "main");
            Check(copy.IsEnabled && x.Text == "452260.5357", "NOVM");
            date.Text = "29.02.2025";
            Check(!copy.IsEnabled && x.Text == "—", "Invalid leap day");
            date.Text = "2026-12-16";
            search.Text = "tskb";
            var toggle = app.Find<CheckBox>("Seasonal");
            toggle.IsChecked = true;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(x.Text == "-3957200.1113", "TSKB CM");
            foreach (char axis in "XYZ")
            {
                var button = app.Find<Button>("Copy" + axis);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(copied == app.Find<TextBlock>(axis.ToString()).Text && (string)button.Content == "ok", "Copy " + axis);
            }
            Render(app, "seasonal");
            var cf = app.Find<RadioButton>("CF");
            cf.IsChecked = true;
            cf.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(x.Text == "-3957200.1106", "TSKB CF");
            var psd = app.Find<CheckBox>("Psd");
            psd.IsChecked = false;
            psd.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(x.Text == "-3957199.6384", "TSKB CF without PSD");
            search.Text = "novosibirsk";
            var list = app.Find<ListBox>("Stations");
            Check(list.Items.Count == 2 && ((Station)list.Items[0]).Code == "NOVJ"
                && ((Station)list.Items[1]).Code == "NOVM", "Name search");
            search.Text = "ts";
            Check(((Station)list.SelectedItem).Code.StartsWith("TS"), "Code search");
            search.Text = "bad station";
            Check(list.Items.Count == 0 && !copy.IsEnabled, "No results");
            search.Text = "novm";
            date.Text = "29022024";
            Check(copy.IsEnabled, "Leap day");
            app.Find<Button>("ShowCalendar").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(app.Find<Calendar>("Days").SelectedDate == new DateTime(2024, 2, 29), "Calendar date");
            app.Find<Popup>("Dates").IsOpen = false;
            var missing = new App(Path.GetFullPath("build"));
            Check(!missing.Find<Button>("CopyY").IsEnabled, "Missing folder");
            Console.WriteLine("Interface checks passed");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
