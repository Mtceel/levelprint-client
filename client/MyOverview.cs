using System.Text.Json.Serialization;

namespace Stapel.Client;

/// <summary>Reply of GET /api/client/me: what the signed-in user sees in the LevelPrint window.</summary>
public class MyOverview
{
    /// <summary>Marker instance: the server doesn't know /api/client/me yet (older server).</summary>
    public static readonly MyOverview Unsupported = new() { IsUnsupported = true };
    [JsonIgnore] public bool IsUnsupported { get; private init; }

    public bool Allowed { get; set; }
    public string? User { get; set; }
    public string? Display { get; set; }
    public string? Organisation { get; set; }
    public List<HeldJob> Held { get; set; } = new();
    public List<RecentJob> Recent { get; set; } = new();
    public MonthUsage Month { get; set; } = new();
    public TotalUsage Total { get; set; } = new();
    public decimal? Budget { get; set; }
    public bool EnforceQuota { get; set; }

    public class HeldJob
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int? Pages { get; set; }
        public int Copies { get; set; } = 1;
        public bool Color { get; set; }
        public bool Duplex { get; set; }
        public string? Paper { get; set; }
        public long? FileSize { get; set; }
        public DateTime ReceivedUtc { get; set; }
        public DateTime? ExpiresUtc { get; set; }
        public decimal Estimate { get; set; }
    }

    public class RecentJob
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Status { get; set; } = "";
        public int Pages { get; set; }
        public string? Printer { get; set; }
        public DateTime WhenUtc { get; set; }
        public decimal? Cost { get; set; }
    }

    public class MonthUsage
    {
        public int Jobs { get; set; }
        public int Pages { get; set; }
        public int ColorPages { get; set; }
        public decimal Spent { get; set; }
    }

    public class TotalUsage
    {
        public int Jobs { get; set; }
        public int Pages { get; set; }
    }

    /// <summary>Sample data for screenshots/tests (LEVELPRINT_DEMO=1).</summary>
    public static MyOverview Demo()
    {
        var now = DateTime.UtcNow;
        return new MyOverview
        {
            Allowed = true, User = "jan.peeters@levelx.be", Display = "Jan Peeters", Organisation = "Level X",
            Budget = 15m, EnforceQuota = true,
            Month = new MonthUsage { Jobs = 14, Pages = 126, ColorPages = 18, Spent = 5.58m },
            Total = new TotalUsage { Jobs = 212, Pages = 1874 },
            Held = new()
            {
                new HeldJob { Id = 1, Name = "Toets wiskunde 5A - versie B.pdf", Pages = 4, Copies = 24, Duplex = true, Paper = "A4", ReceivedUtc = now.AddMinutes(-12), ExpiresUtc = now.AddHours(47.8), Estimate = 2.88m },
                new HeldJob { Id = 2, Name = "Presentatie projectweek.pptx", Pages = 12, Copies = 1, Color = true, Paper = "A4", ReceivedUtc = now.AddHours(-3), ExpiresUtc = now.AddHours(45), Estimate = 1.20m },
                new HeldJob { Id = 3, Name = "Oudercontact planning", Pages = 1, Copies = 2, Paper = "A3", ReceivedUtc = now.AddHours(-30), ExpiresUtc = now.AddHours(18), Estimate = 0.12m },
            },
            Recent = new()
            {
                new RecentJob { Id = 9, Name = "Werkblad Frans H3.docx", Status = "Printed", Pages = 28, Printer = "Lerarenkamer", WhenUtc = now.AddHours(-20), Cost = 0.84m },
                new RecentJob { Id = 8, Name = "Agenda personeelsvergadering", Status = "Printed", Pages = 2, Printer = "Secretariaat", WhenUtc = now.AddDays(-2), Cost = 0.06m },
                new RecentJob { Id = 7, Name = "Affiche opendeurdag.pdf", Status = "Expired", Pages = 1, WhenUtc = now.AddDays(-4) },
            },
        };
    }
}
