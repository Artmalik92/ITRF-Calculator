using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Itrf
{
    internal sealed class Solution
    {
        public string Domes, Number;
        public double[] Position, Velocity;
        public DateTime? Start, End;
    }

    internal sealed class Station
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public readonly List<Solution> Records = new List<Solution>();

        public Solution At(DateTime day)
        {
            var valid = Records.Where(r => (!r.Start.HasValue || day >= r.Start)
                                        && (!r.End.HasValue || day < r.End)).ToList();
            if (valid.Any(r => r.Start.HasValue || r.End.HasValue))
                valid.RemoveAll(r => !r.Start.HasValue && !r.End.HasValue);
            if (valid.Count == 0)
                throw new InvalidDataException("Для " + Code + " на эту дату нет решения в каталоге.");
            if (valid.Count > 1)
                throw new InvalidDataException("Для " + Code + " на эту дату найдено несколько решений.");
            return valid[0];
        }
    }

    internal sealed class Result
    {
        public double[] Coordinates, Velocity;
        public string Psd;
    }

    internal sealed class Catalog
    {
        private const double Year = 365.25;
        private static readonly DateTime Epoch = new DateTime(2020, 1, 1);
        private readonly string folder;
        public readonly string Frame;
        public readonly SortedDictionary<string, Station> Stations =
            new SortedDictionary<string, Station>(StringComparer.Ordinal);

        private static string[] Fields(string line)
        {
            return line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        }

        private static double Number(string s)
        {
            double n;
            if (!Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n)
                || Double.IsNaN(n) || Double.IsInfinity(n))
                throw new InvalidDataException("Ошибка в числовых данных каталога.");
            return n;
        }

        private static DateTime Time(string stamp)
        {
            var parts = stamp.Split(':');
            if (parts.Length != 3) throw new InvalidDataException("Ошибка даты SINEX.");
            int year = Int32.Parse(parts[0]), day = Int32.Parse(parts[1]), sec = Int32.Parse(parts[2]);
            year += year >= 50 ? 1900 : 2000;
            if (day < 1 || day > (DateTime.IsLeapYear(year) ? 366 : 365) || sec < 0 || sec > 86400)
                throw new InvalidDataException("Некорректная дата SINEX: " + stamp);
            return new DateTime(year, 1, 1).AddDays(day - 1).AddSeconds(sec);
        }

        public Catalog(string directory)
        {
            folder = directory;
            if (!Directory.Exists(folder))
                throw new InvalidDataException("Поместите папку Catalogs рядом с программой и перезапустите её.");
            var files = Directory.GetFiles(folder, "ITRF2020*_GNSS.SSC.txt");
            if (files.Length != 1)
                throw new InvalidDataException("В Catalogs нужен один файл ITRF2020*_GNSS.SSC.txt.");
            using (var file = File.OpenText(files[0]))
            {
                var header = Regex.Match(file.ReadLine() ?? "",
                    @"^\s*(ITRF2020(?:-u\d{4})?)\s+STATION POSITIONS AT EPOCH 2020\.0\b");
                Frame = header.Groups[1].Value;
                if (!header.Success || !String.Equals(Path.GetFileName(files[0]),
                    Frame + "_GNSS.SSC.txt", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Проверьте имя файла, реализацию ITRF2020 и эпоху 2020.0 в SSC.");
                string line;
                while ((line = file.ReadLine()) != null)
                {
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    if (line.Length < 36 || line.Substring(26, 4) != "GNSS")
                    {
                        if (Stations.Count == 0) continue;
                        throw new InvalidDataException("Некорректная строка в файле SSC.");
                    }
                    var code = line.Substring(32, 4);
                    var domes = line.Substring(0, 9);
                    var vel = file.ReadLine();
                    if (vel == null || vel.Length < 36 || !vel.StartsWith(domes, StringComparison.Ordinal)
                        || !String.IsNullOrWhiteSpace(vel.Substring(9, 27)))
                        throw new InvalidDataException("Нет строки скоростей для " + code + ".");
                    var p = Fields(line.Substring(36));
                    var v = Fields(vel.Substring(36));
                    if ((p.Length != 6 && p.Length != 9) || v.Length != 6)
                        throw new InvalidDataException("Проверьте запись SSC для " + code + ".");
                    var record = new Solution {
                        Domes = domes, Number = p.Length == 9 ? p[6] : "1",
                        Position = p.Take(3).Select(Number).ToArray(),
                        Velocity = v.Take(3).Select(Number).ToArray()
                    };
                    if (p.Length == 9)
                    {
                        if (p[7] != "00:000:00000") record.Start = Time(p[7]);
                        if (p[8] != "00:000:00000") record.End = Time(p[8]);
                    }
                    if (!Stations.ContainsKey(code))
                        Stations.Add(code, new Station { Code = code, Name = line.Substring(10, 16).Trim() });
                    Stations[code].Records.Add(record);
                }
            }
            if (Stations.Count == 0) throw new InvalidDataException("В файле SSC нет станций GNSS.");
        }

        private string ModelPath(string suffix)
        {
            string path = Path.Combine(folder, Frame + suffix);
            if (!File.Exists(path))
                throw new InvalidDataException("В Catalogs нет файла " + Path.GetFileName(path) + ".");
            return path;
        }

        // Раздел SOLUTION/ESTIMATE содержит пары амплитуда / время релаксации.
        private string ApplyPsd(string code, DateTime day, double[] xyz)
        {
            var enu = new double[3];
            bool started = false, complete = false, available = false, active = false;
            using (var file = File.OpenText(ModelPath("-psd-gnss.snx")))
            {
                string line;
                while ((line = file.ReadLine()) != null)
                {
                    if (line.StartsWith("+SOLUTION/ESTIMATE")) { started = true; continue; }
                    if (!started || line.StartsWith("*") || line.Trim().Length == 0) continue;
                    if (line.StartsWith("-SOLUTION/ESTIMATE")) { complete = true; break; }
                    var a = Fields(line);
                    var t = Fields(file.ReadLine() ?? "");
                    if (a.Length != 10 || t.Length != 10 || !Regex.IsMatch(a[1], @"^A(LOG|EXP)_[ENU]$")
                        || t[1] != "T" + a[1].Substring(1) || a[2] != t[2] || a[5] != t[5]
                        || a[6] != "m" || t[6] != "y")
                        throw new InvalidDataException("Неверная пара параметров PSD в файле SINEX.");
                    if (a[2] != code) continue;
                    available = true;
                    double elapsed = (day - Time(a[5])).TotalDays / Year;
                    if (elapsed <= 0) continue;
                    active = true;
                    double relaxation = Number(t[8]);
                    if (relaxation <= 0) throw new InvalidDataException("Некорректное время релаксации PSD.");
                    double u = elapsed / relaxation;
                    enu["ENU".IndexOf(a[1][5])] += Number(a[8]) *
                        (a[1].StartsWith("ALOG") ? Math.Log(1 + u) : 1 - Math.Exp(-u));
                }
            }
            if (!complete) throw new InvalidDataException("Нет полного раздела SOLUTION/ESTIMATE в файле PSD.");
            if (!active) return available ? "Нет событий до даты" : "Нет модели для станции";

            // Локальные смещения ENU → геоцентрические XYZ на эллипсоиде GRS80.
            double lon = Math.Atan2(xyz[1], xyz[0]);
            double r = Math.Sqrt(xyz[0] * xyz[0] + xyz[1] * xyz[1]);
            double lat = Math.Atan2(xyz[2], r);
            const double e2 = 0.00669438002290;
            for (int i = 0; i < 5; i++)
            {
                double s = Math.Sin(lat);
                double radius = 6378137 / Math.Sqrt(1 - e2 * s * s);
                lat = Math.Atan2(xyz[2] + e2 * radius * s, r);
            }
            double h = enu[2] * Math.Cos(lat) - enu[1] * Math.Sin(lat);
            xyz[0] += h * Math.Cos(lon) - enu[0] * Math.Sin(lon);
            xyz[1] += h * Math.Sin(lon) + enu[0] * Math.Cos(lon);
            xyz[2] += enu[2] * Math.Sin(lat) + enu[1] * Math.Cos(lat);
            return "Учтены";
        }

        private void ApplySeasonal(string code, Solution record, int days, string model, double[] xyz)
        {
            if (model != "CM" && model != "CF") throw new ArgumentException("Выберите CM или CF.");
            var terms = new double?[2, 3];
            int index = -1;
            double angle = 0;
            foreach (var line in File.ReadLines(ModelPath("-Frequencies-XYZ-" + model + ".txt")))
            {
                if (line.StartsWith("Frequency", StringComparison.Ordinal))
                {
                    var head = Fields(line);
                    if (head.Length != 9 || head[7] != "20:" || head[8] != "1")
                        throw new InvalidDataException("Неизвестная эпоха сезонной модели.");
                    double period = Number(head[3]);
                    if (period != Year && period != Year / 2)
                        throw new InvalidDataException("Неизвестный период сезонной модели.");
                    index = period == Year ? 0 : 1;
                    angle = 2 * Math.PI * days / period;
                    continue;
                }
                if (line.Length < 5 || String.CompareOrdinal(line, 1, code, 0, 4) != 0) continue;
                var f = Fields(line);
                if (f.Length != 9) throw new InvalidDataException("Ошибка в таблице " + model + ".");
                if (f[0] != code || f[2] != record.Domes || f[3] != record.Number) continue;
                int axis = "XYZ".IndexOf(f[4], StringComparison.Ordinal);
                if (index < 0 || axis < 0 || f[4].Length != 1 || terms[index, axis].HasValue)
                    throw new InvalidDataException("Ошибка коэффициентов " + model + " для " + code + ".");
                terms[index, axis] = Number(f[5]) * Math.Cos(angle) + Number(f[7]) * Math.Sin(angle);
            }
            for (int i = 0; i < 3; i++)
            {
                double? mm = terms[0, i] + terms[1, i];
                if (!mm.HasValue)
                    throw new InvalidDataException("Неполные данные " + model + " для " + code + " на эту дату.");
                xyz[i] += mm.Value / 1000;
            }
        }

        public Result Calculate(string code, DateTime date, bool psd, string model)
        {
            var day = date.Date;
            var record = Stations[code].At(day);
            int days = (day - Epoch).Days;
            var xyz = new double[3];
            for (int i = 0; i < 3; i++)
                xyz[i] = record.Position[i] + record.Velocity[i] * (days / Year);
            string status = psd ? ApplyPsd(code, day, xyz) : "Отключены";
            if (model != null) ApplySeasonal(code, record, days, model, xyz);
            return new Result { Coordinates = xyz, Velocity = record.Velocity, Psd = status };
        }
    }
}
