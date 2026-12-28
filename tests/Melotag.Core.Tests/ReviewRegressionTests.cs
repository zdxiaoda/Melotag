namespace Melotag.Core.Tests;

using System.Text;
using Melotag.Core.Health;
using Melotag.Core.Lyrics;
using Melotag.Core.Models;
using Melotag.Core.Rename;
using Melotag.Core.Services;
using Melotag.Core.Sources;
using Melotag.Core.Text;
using Melotag.Storage;
using SkiaSharp;

public class ReviewRegressionTests
{
    [Fact]
    public void RegexRenamePlan_MapFields_OnlyReturnsMatchedGroups()
    {
        var plan = RegexRenamePlan.Create(@"^(\d+)\. (.+)$", new Dictionary<int, FieldKey>
        {
            [1] = FieldKey.Track,
            [2] = FieldKey.Title,
        });

        var fields = plan.MapFields("03. Hello");

        Assert.NotNull(fields);
        Assert.Equal(2, fields!.Count);
        Assert.Equal("03", fields[FieldKey.Track]);
        Assert.Equal("Hello", fields[FieldKey.Title]);
        Assert.False(fields.ContainsKey(FieldKey.Artist));
    }

    [Fact]
    public void LrcDocument_OffsetTag_IsConsumedAndDoesNotDoubleShiftOnRoundTrip()
    {
        var doc = LrcDocument.Parse("[offset:+500]\n[00:01.00]a");
        Assert.Single(doc.Lines);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), doc.Lines[0].Times[0]);

        var roundTrip = LrcDocument.Parse(doc.ToLrcText());
        Assert.Single(roundTrip.Lines);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), roundTrip.Lines[0].Times[0]);
    }

    [Fact]
    public void HealthScanner_HugeTrackNumberGap_IsBounded()
    {
        var tracks = new[]
        {
            new HealthTrack("a.flac", "a.flac", CompleteTags(1), true, TimeSpan.FromMinutes(3)),
            new HealthTrack("b.flac", "b.flac", CompleteTags(uint.MaxValue), true, TimeSpan.FromMinutes(3)),
        };

        var reports = HealthScanner.Scan(tracks);

        var gap = Assert.Single(reports[1].Issues, i => i.Kind == HealthIssueKind.TrackNumberGap);
        Assert.NotNull(gap.Detail);
        Assert.True(gap.Detail!.Length < 64);
    }

    [Fact]
    public void HealthScanner_ZeroDuration_IsNotDuplicate()
    {
        var tracks = new[]
        {
            new HealthTrack("a.flac", "a.flac", CompleteTags(), true, TimeSpan.Zero),
            new HealthTrack("b.flac", "b.flac", CompleteTags(), true, TimeSpan.Zero),
        };

        var reports = HealthScanner.Scan(tracks);

        Assert.DoesNotContain(reports.SelectMany(r => r.Issues), i => i.Kind == HealthIssueKind.SuspectedDuplicate);
    }

    [Theory]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1024)]
    public void MatchScore_LongStrings_PooledLevenshteinMatchesExpected(int length)
    {
        var left = new string('a', length);
        var right = new string('a', length - 1) + "b";

        Assert.Equal(1.0 - 1.0 / length, MatchScore.Similarity(left, right), 6);
        Assert.Equal(MatchScore.Similarity(left, right), MatchScore.Similarity(right, left), 6);
    }

    [Fact]
    public void CoverService_Prepare_ConvertsDisallowedInputFormatWhenKeepOriginal()
    {
        using var bitmap = new SKBitmap(120, 80);
        using (var canvas = new SKCanvas(bitmap))
            canvas.Clear(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var service = new CoverService();

        var result = service.Prepare(data.ToArray(), keepOriginal: true, 800, 800, 1024, ["jpg"]);

        Assert.NotNull(result);
        Assert.Equal("image/jpeg", result!.MimeType);
        Assert.Equal(120, result.Width);
        Assert.Equal(80, result.Height);
    }

    [Fact]
    public void CoverService_Normalize_RejectsWhenNoJpgOrPngOutputAllowed()
    {
        using var bitmap = new SKBitmap(100, 100);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 90);
        var service = new CoverService();

        Assert.Null(service.Normalize(data.ToArray(), 800, 800, 1024, ["webp"]));
    }

    [Fact]
    public void CoverService_ValidateOriginal_RejectsOverPixelBudgetPng()
    {
        using var bitmap = new SKBitmap(4100, 4000); // 16.4M pixels
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 50);
        var service = new CoverService();

        Assert.Null(service.ValidateOriginal(data.ToArray(), ["jpg", "png"]));
    }

    [Fact]
    public void MojibakeRepair_AsciiText_ReturnsNoCandidatesWithoutEncodingExceptions()
    {
        Assert.Empty(MojibakeRepair.Candidates("Hello World 123"));
        Assert.Empty(MojibakeRepair.Candidates(null));
    }

    [Fact]
    public async Task ChineseConversionService_MultipleInstances_AreSerializedCorrectly()
    {
        var services = Enumerable.Range(0, 4).Select(_ => new ChineseConversionService()).ToArray();
        var tasks = services.Select(service => Task.Run(() =>
        {
            for (var i = 0; i < 50; i++)
                Assert.Equal("漢字", service.ToTraditional("汉字"));
        }, TestContext.Current.CancellationToken));

        await Task.WhenAll(tasks);
    }

    [Fact]
    public void HistoryStore_AfterClearAll_ImmediateSnapshotsHaveUniqueSerialAndStayOrdered()
    {
        var dir = Directory.CreateTempSubdirectory("melotag-history-seed-").FullName;
        try
        {
            var dbPath = Path.Combine(dir, "history.db");
            var store = new SqliteHistoryStore(dbPath);
            store.Initialize();
            store.AddSnapshot("C:\\music\\a.mp3", new TrackTags { Title = "one" });

            // 模拟缺少 app_config 行的旧库/外部清空，真正进入 SeedCounter 路径。
            using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
            {
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM tag_history; DELETE FROM app_config;";
                cmd.ExecuteNonQuery();
            }

            for (var i = 0; i < 20; i++)
                store.AddSnapshot("C:\\music\\a.mp3", new TrackTags { Title = "t" + i });

            var history = store.GetHistory("C:\\music\\a.mp3");
            Assert.Equal(20, history.Count);
            Assert.Equal(20, history.Select(h => h.Serial).Distinct().Count());
            Assert.Equal("t19", history[0].Tags.Title);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LocalizationResources_AllLanguagesHaveSameKeysPlaceholdersAndValidMime()
    {
        var root = FindRepoRoot();
        foreach (var folder in new[] { "src/Melotag.UI/Localization", "src/Melotag.Core/Localization" })
        {
            var prefix = folder.Contains("Core") ? "CoreStrings" : "Strings";
            var files = new[]
            {
                Path.Combine(root, folder, prefix + ".resx"),
                Path.Combine(root, folder, prefix + ".en.resx"),
                Path.Combine(root, folder, prefix + ".ja.resx"),
            };
            var maps = files.Select(ParseResx).ToList();

            foreach (var f in files)
                Assert.Contains("<value>text/microsoft-resx</value>", File.ReadAllText(f));

            var expected = maps[0].Keys.OrderBy(k => k).ToList();
            foreach (var map in maps.Skip(1))
                Assert.Equal(expected, map.Keys.OrderBy(k => k).ToList());

            foreach (var (key, value) in maps[0])
            {
                var placeholders = Placeholders(value);
                foreach (var map in maps.Skip(1))
                    Assert.Equal(placeholders, Placeholders(map[key]));
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_UnauthorizedRead_DoesNotQuarantineValidFile()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("melotag-settings-perm-").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{}");
            File.SetUnixFileMode(path, UnixFileMode.None);
            try
            {
                var settings = new JsonSettingsStore(path).Load();
                Assert.Equal(7, settings.SettingsVersion);
                Assert.True(File.Exists(path));
                Assert.Empty(Directory.GetFiles(dir, "settings.json.bad-*"));
            }
            finally
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static Dictionary<string, string> ParseResx(string path)
    {
        var doc = System.Xml.Linq.XDocument.Load(path);
        return doc.Root!.Elements("data").ToDictionary(
            e => e.Attribute("name")!.Value,
            e => e.Element("value")?.Value ?? "");
    }

    private static string Placeholders(string value) =>
        string.Join(",", System.Text.RegularExpressions.Regex.Matches(value, @"\{(\d+)(?:[^}]*)\}")
            .Select(m => m.Groups[1].Value).Distinct().OrderBy(v => v));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Melotag.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found");
    }

    private static TrackTags CompleteTags(uint? track = 1) => new()
    {
        Title = "晴天",
        Artist = "周杰伦",
        Album = "叶惠美",
        AlbumArtist = "周杰伦",
        Year = 2003,
        Track = track,
        Lyrics = "故事的小黄花",
    };
}
