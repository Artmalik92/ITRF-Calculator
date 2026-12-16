using System;
using System.Globalization;
using System.Linq;
using Itrf;

class Check
{
    static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Catalog catalog = new Catalog(args[0]);
        string input;
        while ((input = Console.ReadLine()) != null)
        {
            var fields = input.Split(' ');
            try
            {
                var result = catalog.Calculate(fields[0], DateTime.ParseExact(fields[1], "yyyy-MM-dd", null),
                    fields[2] == "1", fields[3] == "-" ? null : fields[3]);
                Console.WriteLine(String.Join(" ", result.Coordinates.Concat(result.Velocity).Select(x => x.ToString("R"))));
            }
            catch (System.IO.InvalidDataException) { Console.WriteLine("error"); }
        }
    }
}
