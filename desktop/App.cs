using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Calendar = System.Windows.Controls.Calendar;

namespace Itrf
{
    internal sealed class App
    {
        private static readonly CultureInfo Numeric = CultureInfo.InvariantCulture;
        internal readonly Window Window;
        private readonly TextBox search, date;
        private readonly Popup suggestions, dates;
        private readonly ListBox stations;
        private readonly Calendar days;
        private readonly CheckBox psd, seasonal;
        private readonly RadioButton cm;
        private readonly TextBlock status, error, hint;
        private readonly TextBlock[] coordinates, velocities;
        private readonly Button[] copy;
        private readonly Action<string> writeClipboard;
        private readonly DispatcherTimer feedback = new DispatcherTimer();
        private Catalog catalog;
        private Station selected;
        private bool updating;

        [STAThread]
        public static void Main()
        {
            try
            {
                var app = new Application();
                app.Run(new App(AppDomain.CurrentDomain.BaseDirectory).Window);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "Калькулятор ITRF", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        internal T Find<T>(string name) where T : class
        {
            return (T)Window.FindName(name);
        }

        internal App(string directory, Action<string> writeClipboard = null)
        {
            this.writeClipboard = writeClipboard ?? Clipboard.SetText;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
                Window = (Window)XamlReader.Load(stream);
            search = Find<TextBox>("Search");
            date = Find<TextBox>("Date");
            suggestions = Find<Popup>("Suggestions");
            dates = Find<Popup>("Dates");
            stations = Find<ListBox>("Stations");
            days = Find<Calendar>("Days");
            psd = Find<CheckBox>("Psd");
            seasonal = Find<CheckBox>("Seasonal");
            cm = Find<RadioButton>("CM");
            hint = Find<TextBlock>("StationHint");
            status = Find<TextBlock>("Status");
            error = Find<TextBlock>("Error");
            coordinates = "XYZ".Select(c => Find<TextBlock>(c.ToString())).ToArray();
            velocities = "XYZ".Select(c => Find<TextBlock>("V" + c)).ToArray();
            copy = "XYZ".Select(c => Find<Button>("Copy" + c)).ToArray();
            date.Text = DateTime.Today.ToString("dd.MM.yyyy", Numeric);
            try
            {
                catalog = new Catalog(Path.Combine(directory, "Catalogs"));
            }
            catch (Exception ex)
            {
                Find<Grid>("Inputs").IsEnabled = Find<Border>("Options").IsEnabled = false;
                Clear();
                Message(Describe(ex));
                return;
            }

            Find<TextBlock>("Frame").Text = catalog.Frame;
            ConfigureSearch();
            ConfigureCalendar();
            foreach (var toggle in new ToggleButton[] { psd, seasonal, cm, Find<RadioButton>("CF") })
                toggle.Click += delegate { Refresh(); };
            foreach (var button in copy) button.Click += CopyValue;
            feedback.Interval = TimeSpan.FromSeconds(1.2);
            feedback.Tick += delegate { ResetCopy(); };
            Window.Deactivated += delegate { suggestions.IsOpen = dates.IsOpen = false; };
            Choose(catalog.Stations.ContainsKey("NOVM") ? catalog.Stations["NOVM"] : catalog.Stations.Values.First());
        }

        private void ConfigureSearch()
        {
            search.GotKeyboardFocus += delegate { search.SelectAll(); };
            search.PreviewMouseLeftButtonDown += (s, e) => {
                if (!search.IsKeyboardFocused)
                {
                    search.Focus();
                    search.SelectAll();
                    e.Handled = true;
                }
            };
            search.TextChanged += delegate {
                if (updating) return;
                selected = null;
                string term = search.Text.Trim().ToUpperInvariant();
                hint.Visibility = term.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                Station exact;
                if (catalog.Stations.TryGetValue(term, out exact))
                {
                    selected = exact;
                    suggestions.IsOpen = false;
                    Refresh();
                }
                else
                {
                    Clear();
                    Filter(term);
                    Message(stations.Items.Count == 0 ? "Станция не найдена. Проверьте код или название." : "");
                }
            };
            search.PreviewKeyDown += SearchKey;
            search.LostKeyboardFocus += (s, e) => {
                if (!stations.IsKeyboardFocusWithin && !suggestions.IsMouseOver)
                    suggestions.IsOpen = false;
                if (selected != null && !updating) ShowSelected();
            };
            Find<Button>("ShowList").Click += delegate {
                search.Focus();
                search.SelectAll();
                Filter(selected == null ? search.Text.Trim().ToUpperInvariant() : "");
            };
            stations.PreviewMouseLeftButtonDown += (s, e) => {
                var item = ItemsControl.ContainerFromElement(stations, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (item == null) return;
                e.Handled = true;
                Choose((Station)item.Content);
                search.Focus();
                search.SelectAll();
            };
            stations.PreviewKeyDown += SearchKey;
        }

        private void Filter(string term)
        {
            var results = catalog.Stations.Values
                .Where(s => s.Code.Contains(term) || s.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(s => s.Code.StartsWith(term, StringComparison.Ordinal) ? 0 : s.Code.Contains(term) ? 1 : 2)
                .ToList();
            stations.ItemsSource = results;
            suggestions.IsOpen = results.Count > 0;
            if (results.Count == 0) return;
            stations.SelectedItem = selected ?? results[0];
            stations.ScrollIntoView(stations.SelectedItem);
        }

        private void SearchKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) suggestions.IsOpen = false;
            else if (e.Key == Key.Down || e.Key == Key.Up)
            {
                if (!suggestions.IsOpen) Filter(selected == null ? search.Text.Trim().ToUpperInvariant() : "");
                else
                {
                    int next = stations.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                    if (next >= 0 && next < stations.Items.Count)
                    {
                        stations.SelectedIndex = next;
                        stations.ScrollIntoView(stations.SelectedItem);
                    }
                }
            }
            else if ((e.Key == Key.Enter || e.Key == Key.Tab) && suggestions.IsOpen)
            {
                Choose((Station)stations.SelectedItem);
                if (e.Key == Key.Tab) return;
                search.Focus();
                search.SelectAll();
            }
            else if (e.Key == Key.Enter && selected != null) Choose(selected);
            else return;
            e.Handled = true;
        }

        private void ShowSelected()
        {
            updating = true;
            search.Text = selected.Code + "    " + selected.Name;
            hint.Visibility = Visibility.Collapsed;
            updating = false;
        }

        private void Choose(Station station)
        {
            selected = station;
            suggestions.IsOpen = false;
            ShowSelected();
            Refresh();
        }

        private bool ReadDate(out DateTime result)
        {
            return DateTime.TryParseExact(date.Text.Trim(),
                new[] { "d.M.yyyy", "d-M-yyyy", "yyyy-M-d", "ddMMyyyy" },
                Numeric, DateTimeStyles.None, out result);
        }

        private void ConfigureCalendar()
        {
            date.TextChanged += delegate { Refresh(); };
            date.GotKeyboardFocus += delegate { date.SelectAll(); };
            date.PreviewMouseLeftButtonDown += (s, e) => {
                if (!date.IsKeyboardFocused) { date.Focus(); date.SelectAll(); e.Handled = true; }
            };
            date.LostKeyboardFocus += delegate {
                DateTime value;
                if (ReadDate(out value)) date.Text = value.ToString("dd.MM.yyyy", Numeric);
            };
            Find<Button>("ShowCalendar").Click += delegate {
                DateTime value;
                if (!ReadDate(out value)) value = DateTime.Today;
                days.DisplayMode = CalendarMode.Month;
                days.SelectedDate = days.DisplayDate = value;
                dates.IsOpen = true;
                days.Focus();
            };
            days.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((s, e) => {
                if (e.ChangedButton != MouseButton.Left) return;
                // CalendarItem can capture the mouse while selecting a day.
                var target = days.InputHitTest(e.GetPosition(days)) as DependencyObject;
                while (target is Visual && !(target is CalendarDayButton))
                    target = VisualTreeHelper.GetParent(target);
                if (target is CalendarDayButton)
                    Window.Dispatcher.BeginInvoke(new Action(AcceptDay));
            }), true);
            days.PreviewKeyDown += (s, e) => {
                if (e.Key == Key.Escape) dates.IsOpen = false;
                else if (e.Key == Key.Enter && days.DisplayMode == CalendarMode.Month) AcceptDay();
                else return;
                e.Handled = true;
            };
        }

        private void AcceptDay()
        {
            if (days.SelectedDate.HasValue)
                date.Text = days.SelectedDate.Value.ToString("dd.MM.yyyy", Numeric);
            dates.IsOpen = false;
        }

        private void ResetCopy()
        {
            feedback.Stop();
            foreach (var b in copy) b.Content = "copy";
        }

        private void CopyValue(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            ResetCopy();
            try
            {
                writeClipboard(coordinates[Array.IndexOf(copy, button)].Text);
                Message("");
                button.Content = "ok";
                feedback.Start();
            }
            catch (ExternalException)
            {
                Message("Буфер обмена занят. Повторите копирование.");
            }
        }

        private void Message(string text)
        {
            error.Text = text;
            error.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string Describe(Exception ex)
        {
            if (ex is InvalidDataException) return ex.Message;
            if (ex is IOException || ex is UnauthorizedAccessException)
                return "Не удалось прочитать файлы в Catalogs. Проверьте доступ и перезапустите программу.";
            if (ex is FormatException || ex is ArgumentException || ex is OverflowException)
                return "Некорректный формат данных. Проверьте файлы в Catalogs.";
            throw ex;
        }

        private void Clear()
        {
            ResetCopy();
            foreach (var b in copy) b.IsEnabled = false;
            foreach (var v in coordinates.Concat(velocities)) v.Text = "—";
            status.Text = "";
        }

        private void Refresh()
        {
            Clear();
            Message("");
            DateTime day;
            if (!ReadDate(out day))
            {
                Message("Введите существующую дату в формате ДД.ММ.ГГГГ.");
                return;
            }
            if (selected == null)
            {
                Message("Выберите станцию из списка.");
                return;
            }
            try
            {
                var model = seasonal.IsChecked == true ? (cm.IsChecked == true ? "CM" : "CF") : null;
                var result = catalog.Calculate(selected.Code, day, psd.IsChecked == true, model);
                status.Text = result.Psd;
                for (int i = 0; i < 3; i++)
                {
                    coordinates[i].Text = result.Coordinates[i].ToString("F4", Numeric);
                    velocities[i].Text = result.Velocity[i].ToString("+0.00000;-0.00000;0.00000", Numeric);
                    copy[i].IsEnabled = true;
                }
            }
            catch (Exception ex) { Message(Describe(ex)); }
        }
    }
}
