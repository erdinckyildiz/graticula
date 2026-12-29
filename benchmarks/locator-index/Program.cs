// ADR-326 conditions 1 and 3: the point-address locator's index over ~1M generated address points.
//
//   dotnet run -c Release -- [points] [--full]
//
// Generates a Turkish-shaped address layer (il, ilçe, mahalle, street, door number) from a fixed seed, builds the
// index, and reports build time, managed heap after a full collection, query latency, and the precision and recall
// of the first candidate on a held-out set of misspelled queries generated from points the generator was not tuned on.
// Nothing here is a real person's address: the province names are public place names, everything below them is made
// up from a word list.

using System.Diagnostics;
using System.Globalization;
using Graticula.Geocoding;
using Graticula.Geocoding.Locators;

if (args.Contains("--streets"))
{
    Streets.Run(args.FirstOrDefault(a => int.TryParse(a, out _)) is { } wanted ? int.Parse(wanted, CultureInfo.InvariantCulture) : 500_000);
    return;
}

int target = args.FirstOrDefault(a => int.TryParse(a, out _)) is { } n ? int.Parse(n, CultureInfo.InvariantCulture) : 1_000_000;
bool full = args.Contains("--full") || args.Contains("--full-only");
bool fullOnly = args.Contains("--full-only");
int seed = args.FirstOrDefault(a => a.StartsWith("--seed=", StringComparison.Ordinal)) is { } s ? int.Parse(s[7..], CultureInfo.InvariantCulture) : 20261208;

string[] provinces =
[
    "Adana", "Adıyaman", "Afyonkarahisar", "Ağrı", "Amasya", "Ankara", "Antalya", "Artvin", "Aydın", "Balıkesir", "Bilecik",
    "Bingöl", "Bitlis", "Bolu", "Burdur", "Bursa", "Çanakkale", "Çankırı", "Çorum", "Denizli", "Diyarbakır", "Edirne",
    "Elazığ", "Erzincan", "Erzurum", "Eskişehir", "Gaziantep", "Giresun", "Gümüşhane", "Hakkari", "Hatay", "Isparta",
    "Mersin", "İstanbul", "İzmir", "Kars", "Kastamonu", "Kayseri", "Kırklareli", "Kırşehir", "Kocaeli", "Konya", "Kütahya",
    "Malatya", "Manisa", "Kahramanmaraş", "Mardin", "Muğla", "Muş", "Nevşehir", "Niğde", "Ordu", "Rize", "Sakarya", "Samsun",
    "Siirt", "Sinop", "Sivas", "Tekirdağ", "Tokat", "Trabzon", "Tunceli", "Şanlıurfa", "Uşak", "Van", "Yozgat", "Zonguldak",
    "Aksaray", "Bayburt", "Karaman", "Kırıkkale", "Batman", "Şırnak", "Bartın", "Ardahan", "Iğdır", "Yalova", "Karabük",
    "Kilis", "Osmaniye", "Düzce",
];

string[] words =
[
    "Atatürk", "Cumhuriyet", "İnönü", "Gazi", "Fatih", "Mimar Sinan", "Lale", "Gül", "Menekşe", "Barış", "Kurtuluş",
    "İstiklal", "Hürriyet", "Zafer", "Yıldız", "Çamlık", "Pınar", "Bahçelievler", "Yeşilyurt", "Kocatepe", "Şehitler",
    "Esentepe", "Çiçek", "Papatya", "Sakarya", "Mevlana", "Yunus Emre", "Akasya", "Ihlamur", "Söğüt", "Kardelen",
    "Değirmen", "Çarşı", "Okul", "Cami", "Hastane", "Istasyon", "Orman", "Deniz", "Güneş", "Ay", "Yaşar Kemal",
    "Namık Kemal", "Ziya Gökalp", "Kazım Karabekir", "Fevzi Çakmak", "Alparslan", "Malazgirt", "Selçuklu", "Osmangazi",
    "Orhan Gazi", "Hacı Bayram", "Ulubatlı Hasan", "Çınar", "Kavak", "Zeytin", "Narlı", "Üzüm", "Bağlar", "Göztepe",
    "Kuşadası", "Ilgaz", "Uludağ", "Erciyes", "Toros", "Fırat", "Dicle", "Kızılırmak", "Yeşilırmak", "Seyhan", "Ceyhan",
];

string[] neighbourhoodSuffix = ["", " Yeni", " Merkez", " Aşağı", " Yukarı"];

Random random = new(seed);
List<AddressPoint> points = new(target);
long oid = 1;
int districtsPer = 8, mahallePer = 12, streetsPer = 6;
int doorsPerStreet = Math.Max(1, target / (provinces.Length * districtsPer * mahallePer * streetsPer));

foreach ((string il, int pi) in provinces.Select((p, i) => (p, i)))
{
    double ilX = 26 + (pi % 12) * 1.5, ilY = 36.5 + (pi / 12) * 0.9;

    for (int d = 0; d < districtsPer && points.Count < target; d++)
    {
        string ilce = d == 0 ? "Merkez" : words[(pi * 7 + d * 13) % words.Length] + (d % 2 == 0 ? "" : "lı");
        double dX = ilX + (d % 4) * 0.2, dY = ilY + (d / 4) * 0.2;

        for (int m = 0; m < mahallePer && points.Count < target; m++)
        {
            string mahalle = words[(pi * 3 + d * 5 + m * 11) % words.Length] + neighbourhoodSuffix[m % neighbourhoodSuffix.Length] + " Mahallesi";
            double mX = dX + (m % 4) * 0.04, mY = dY + (m / 4) * 0.04;
            string postal = ((pi + 1) * 1000 + d * 100 + m * 5).ToString("00000", CultureInfo.InvariantCulture);
            HashSet<string> streetsHere = [];

            for (int st = 0; st < streetsPer && points.Count < target; st++)
            {
                string street;

                do
                {
                    street = random.Next(4) switch
                    {
                        0 => $"{random.Next(1000, 3000)}. Sokak",
                        1 => words[random.Next(words.Length)] + " Caddesi",
                        2 => words[random.Next(words.Length)] + " Sokak",
                        _ => words[random.Next(words.Length)] + (random.Next(5) == 0 ? " Bulvarı" : " Sokağı"),
                    };
                }
                // Unique within the mahalle as the index compares them: "Kavak Sokak" and "Kavak Sokağı" are one street.
                while (!streetsHere.Add(string.Join(' ', AddressText.NameWords(street).Select(w => w.Text))));

                double sX = mX + random.NextDouble() * 0.03, sY = mY + random.NextDouble() * 0.03;
                double dx = (random.NextDouble() - 0.5) * 0.0004, dy = (random.NextDouble() - 0.5) * 0.0004;

                for (int door = 1; door <= doorsPerStreet && points.Count < target; door++)
                {
                    string number = door.ToString(CultureInfo.InvariantCulture) + (random.Next(10) == 0 ? "/A" : "");
                    AddressPoint point = new(oid++, sX + door * dx, sY + door * dy)
                    {
                        HouseNumber = number, Street = street, Neighborhood = mahalle, District = ilce, City = il, Postal = postal,
                    };

                    if (full)
                    {
                        point = point with { FullAddress = $"{mahalle} {street} No:{number} {ilce}/{il}" };
                    }

                    points.Add(point);
                }
            }
        }
    }
}

Console.WriteLine($"points generated: {points.Count:N0} ({doorsPerStreet} doors a street), fullAddress: {full}, only: {fullOnly}");

// ---------------------------------------------------------------- build

// Measured with the generated layer held both times, so the difference is the index alone.
GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
long baseline = GC.GetTotalMemory(forceFullCollection: true);
Stopwatch watch = Stopwatch.StartNew();
// --full-only: the layer has a full-address field and nothing else, so every point is found through it.
AddressIndex index = AddressIndex.Build(fullOnly
    ? points.Select(p => new AddressPoint(p.Id, p.Longitude, p.Latitude) { FullAddress = p.FullAddress })
    : points);
watch.Stop();

List<AddressPoint> sample = [.. Enumerable.Range(0, 3000).Select(_ => points[random.Next(points.Count)])];

GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
GC.WaitForPendingFinalizers();
long after = GC.GetTotalMemory(forceFullCollection: true);

Console.WriteLine($"build: {watch.ElapsedMilliseconds:N0} ms; streets {index.StreetCount:N0}, localities {index.LocalityCount:N0}, words {index.WordCount:N0}");
Console.WriteLine($"managed heap held by the index: {(after - baseline) / 1048576.0:N1} MiB ({(double)(after - baseline) / index.Count:N0} bytes a point)");
Console.WriteLine($"process working set: {Environment.WorkingSet / 1048576.0:N0} MiB (the generated layer is still held, for judging)");

// D-525: the index written to a file and read back, against building it again.
string file = Path.Combine(Path.GetTempPath(), $"locator-bench-{Environment.ProcessId}.idx");
Stopwatch io = Stopwatch.StartNew();
using (FileStream written = File.Create(file))
{
    index.Write(written);
}
io.Stop();
long bytes = new FileInfo(file).Length;
List<long> reads = [];
AddressIndex? again = null;
for (int i = 0; i < 3; i++)
{
    GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    Stopwatch rw = Stopwatch.StartNew();
    using FileStream readBack = File.OpenRead(file);
    again = AddressIndex.Read(new BufferedStream(readBack, 1 << 20));
    rw.Stop();
    reads.Add(rw.ElapsedMilliseconds);
}
File.Delete(file);
Console.WriteLine($"written: {bytes / 1048576.0:N1} MiB in {io.ElapsedMilliseconds:N0} ms; read back in {string.Join(", ", reads)} ms (built in {watch.ElapsedMilliseconds:N0} ms)");


// ---------------------------------------------------------------- queries

string Fold(string text) => AddressText.Fold(text).Replace('ı', 'i');

string Typo(string word)
{
    // A mistyped number is another address, not a misspelling of this one.
    if (word.Length < 5 || word.Any(char.IsDigit))
    {
        return word;
    }

    int at = random.Next(1, word.Length - 1);
    return random.Next(4) switch
    {
        0 => word.Remove(at, 1),
        1 => word[..at] + word[at + 1] + word[at] + word[(at + 2)..],
        2 => word[..at] + (char)('a' + random.Next(26)) + word[(at + 1)..],
        _ => word[..at] + word[at] + word[at..],
    };
}

string Abbreviate(string street) => random.Next(3) switch
{
    0 => street.Replace("Caddesi", "Cad.").Replace("Sokağı", "Sk.").Replace("Sokak", "Sok.").Replace("Bulvarı", "Blv."),
    1 => street.Replace("Caddesi", "Cd").Replace("Sokağı", "Sokak").Replace("Sokak", "Sk").Replace("Bulvarı", "Bulv"),
    _ => street,
};

(string Query, long Expected, bool Mahalle) Misspelled(AddressPoint p)
{
    string street = Abbreviate(p.Street!);
    string[] streetWords = street.Split(' ');
    int typoWord = random.Next(streetWords.Length);
    streetWords[typoWord] = Typo(streetWords[typoWord]);
    street = string.Join(' ', streetWords);
    string number = random.Next(3) switch { 0 => "No:" + p.HouseNumber, 1 => p.HouseNumber!.Replace("/", ""), _ => p.HouseNumber! };
    bool withMahalle = random.Next(2) != 0;
    string mahalle = !withMahalle ? "" : " " + p.Neighborhood!.Replace("Mahallesi", random.Next(2) == 0 ? "Mah." : "Mh.");
    string locality = random.Next(2) == 0 ? $" {p.District} {p.City}" : $" {p.District}/{p.City}";
    string q = $"{street} {number}{mahalle}{locality}";

    // A second typo in the locality, a third of the time; case and Turkish letters dropped, a third of the time each.
    if (random.Next(3) == 0)
    {
        q = q.Replace(p.City!, Typo(p.City!));
    }

    q = random.Next(3) switch { 0 => Fold(q), 1 => q.ToUpperInvariant(), _ => q };
    return (q, p.Id, withMahalle);
}

// Every point by id, for judging an answer.
Dictionary<long, AddressPoint> byId = points.ToDictionary(p => p.Id);

string Canonical(string? name) => string.Join(' ', AddressText.NameWords(name).Select(w => w.Text));

// An answer is acceptable when it is the point, or a point the request cannot tell from it: the same street, number,
// ilçe and il — and mahalle, when the request named one. Real data has the same street name in several mahalleler of an
// ilçe, and a request that leaves the mahalle out has two right answers; ArcGIS calls that a tie.
bool Acceptable(GeocodePlace found, long expected, bool withMahalle)
{
    if (found.Key == "P" + expected.ToString(CultureInfo.InvariantCulture))
    {
        return true;
    }

    if (found.Key is not { } key || !key.StartsWith('P') || !byId.TryGetValue(long.Parse(key[1..], CultureInfo.InvariantCulture), out AddressPoint? got))
    {
        return false;
    }

    AddressPoint want = byId[expected];
    return Canonical(got.Street) == Canonical(want.Street) && AddressText.HouseNumber(got.HouseNumber) == AddressText.HouseNumber(want.HouseNumber)
        && got.District == want.District && got.City == want.City && (!withMahalle || got.Neighborhood == want.Neighborhood);
}

// Warm-up on queries that are not measured.
foreach (AddressPoint p in sample.Take(200))
{
    index.Search(new GeocodeSearch(Misspelled(p).Query, 5));
}

List<(string Query, long Expected, bool Mahalle)> heldOut = [.. sample.Skip(1000).Take(2000).Select(Misspelled)];
List<double> latencies = new(heldOut.Count);
int answered = 0, correctAnswered = 0, correctFirst = 0, correctInFive = 0;
const double Threshold = 80;

foreach ((string query, long expected, bool withMahalle) in heldOut)
{
    long started = Stopwatch.GetTimestamp();
    IReadOnlyList<GeocodePlace> found = index.Search(new GeocodeSearch(query, 5));
    latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    bool first = found.Count > 0 && Acceptable(found[0], expected, withMahalle);

    if (first)
    {
        correctFirst++;
    }

    if (found.Any(f => Acceptable(f, expected, withMahalle)))
    {
        correctInFive++;
    }

    if (found.Count > 0 && found[0].Score >= Threshold)
    {
        answered++;

        if (first)
        {
            correctAnswered++;
        }
    }
}

int same = 0;
foreach ((string query, _, _) in heldOut.Take(500))
{
    string a = string.Join("|", index.Search(new GeocodeSearch(query, 5)).Select(f => f.Key + ":" + f.Score + ":" + f.Name));
    string b = string.Join("|", again!.Search(new GeocodeSearch(query, 5)).Select(f => f.Key + ":" + f.Score + ":" + f.Name));
    same += a == b ? 1 : 0;
}
Console.WriteLine($"read-back index answers the same as the built one: {same}/500");

latencies.Sort();
double P(double q) => latencies[(int)Math.Min(latencies.Count - 1, Math.Floor(q * latencies.Count))];
Console.WriteLine($"query latency over {latencies.Count} misspelled queries: p50 {P(0.50):N2} ms, p95 {P(0.95):N2} ms, p99 {P(0.99):N2} ms, max {latencies[^1]:N2} ms");
Console.WriteLine($"first candidate acceptable: {correctFirst}/{heldOut.Count} = {(double)correctFirst / heldOut.Count:P1}; in the first five: {(double)correctInFive / heldOut.Count:P1}");
Console.WriteLine($"at score >= {Threshold}: precision {(answered == 0 ? 0 : (double)correctAnswered / answered):P1} ({correctAnswered}/{answered}), recall {(double)correctAnswered / heldOut.Count:P1}");

// Reverse geocoding.
List<double> reverse = [];

foreach (AddressPoint p in sample.Take(1000))
{
    long started = Stopwatch.GetTimestamp();
    index.Reverse(p.Longitude + 0.00002, p.Latitude + 0.00002, 100);
    reverse.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
}

reverse.Sort();
Console.WriteLine($"reverse latency over {reverse.Count}: p50 {reverse[reverse.Count / 2]:N3} ms, p95 {reverse[(int)(reverse.Count * 0.95)]:N3} ms");

// A few misses, for reading.
foreach ((string query, long expected, bool withMahalle) in heldOut.Where((h, i) => i % 3 == 0).Take(700))
{
    IReadOnlyList<GeocodePlace> found = index.Search(new GeocodeSearch(query, 1));

    if (found.Count == 0 || !Acceptable(found[0], expected, withMahalle))
    {
        Console.WriteLine($"  miss: '{query}' -> {(found.Count == 0 ? "nothing" : $"{found[0].Street} {found[0].HouseNumber}, {found[0].Neighborhood}, {found[0].District} ({found[0].Score})")}");
    }
}
