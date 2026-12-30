// ADR-380 §4: the same index over street lines with house-number ranges.
//
//   dotnet run -c Release -- --streets [segments]
//
// A grid of made-up streets in 81 made-up cities, each segment 100 metres long with its own range on both sides. Reports the build time, the
// managed heap after a full collection, and the latency of the four questions: a number, an intersection, a place, and the letters of a suggest.

using System.Diagnostics;
using System.Globalization;
using Graticula.Geocoding;
using Graticula.Geocoding.Locators;

internal static class Streets
{
    public static void Run(int wanted)
    {
        const double Step = 0.001;
        const int Cities = 81;
        int side = Math.Max(2, (int)Math.Sqrt(wanted / 2.0 / Cities));
        List<StreetSegment> segments = new(wanted);
        string[] names = ["Lale", "Gül", "Atatürk", "Cumhuriyet", "Çınar", "Menekşe", "Barış", "İnönü", "Yıldız", "Pınar"];
        string Name(int city, bool across, int i) => $"{names[(city + i) % names.Length]} {i + 1}. {(across ? "Cadde" : "Sokak")}";

        for (int city = 0; city < Cities; city++)
        {
            double x0 = 26 + (city % 12 * 1.5), y0 = 36.5 + (city / 12 * 0.9);

            foreach (bool across in (bool[])[true, false])
            {
                for (int i = 0; i < side; i++)
                {
                    for (int j = 0; j < side; j++)
                    {
                        (double x, double y) = across ? (x0 + (j * Step), y0 + (i * Step)) : (x0 + (i * Step), y0 + (j * Step));
                        (double tx, double ty) = across ? (x + Step, y) : (x, y + Step);
                        int low = j * 20;
                        AddressSide Side(int first) => new((low + first).ToString(CultureInfo.InvariantCulture), (low + first + 18).ToString(CultureInfo.InvariantCulture))
                        {
                            City = $"Il {city}", District = $"Ilce {city}-{i / 20}",
                        };
                        segments.Add(new StreetSegment(segments.Count + 1, Name(city, across, i), [(x, y), (tx, ty)], Side(1), Side(2)));
                    }
                }
            }
        }

        long before = GC.GetTotalMemory(forceFullCollection: true);
        Stopwatch clock = Stopwatch.StartNew();
        AddressIndex index = AddressIndex.Build([], segments);
        double build = clock.Elapsed.TotalSeconds;
        double heap = (GC.GetTotalMemory(forceFullCollection: true) - before) / 1048576.0;
        Console.WriteLine($"{segments.Count:N0} segments, {index.IntersectionCount:N0} intersections; build {build:0.0} s; index {heap:0.0} MiB");

        Random random = new(20261229);
        (int City, int I, int J) Any() => (random.Next(Cities), random.Next(side), random.Next(side));
        Measure("number", () =>
        {
            (int c, int i, int j) = Any();
            return index.Search(new GeocodeSearch($"{Name(c, true, i)} {(j * 20) + 7} Il {c}", 10)).Any(p => p.Kind == GeocodePlaceKind.StreetAddress);
        });
        Measure("intersection", () =>
        {
            (int c, int i, int j) = Any();
            return index.Search(new GeocodeSearch($"{Name(c, true, i)} & {Name(c, false, j)}, Il {c}", 10)).Any(p => p.Kind == GeocodePlaceKind.StreetInt);
        });
        Measure("reverse", () =>
        {
            (int c, int i, int j) = Any();
            return index.Reverse(26 + (c % 12 * 1.5) + ((j + 0.4) * Step), 36.5 + (c / 12 * 0.9) + (i * Step) + 0.00005, 100) is not null;
        });

        static void Measure(string what, Func<bool> ask)
        {
            const int Times = 400;
            double[] took = new double[Times];
            int found = 0;

            for (int i = -20; i < Times; i++)
            {
                long start = Stopwatch.GetTimestamp();
                bool answered = ask();

                if (i >= 0)
                {
                    took[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    found += answered ? 1 : 0;
                }
            }

            Array.Sort(took);
            Console.WriteLine($"{what}: found {found} of {Times}; p50 {took[Times / 2]:0.00} ms, p95 {took[Times * 95 / 100]:0.00} ms");
        }
    }
}
