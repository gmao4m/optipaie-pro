using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Admin.Api
{
    /// <summary>1.61.0 — one line of « Abonnements en ligne » (admin_online_subscriptions, migration 0015).</summary>
    public sealed class OnlineSubscriptionRow
    {
        [JsonProperty("license_id")] public string LicenseId { get; set; }
        [JsonProperty("license_key")] public string LicenseKey { get; set; }
        [JsonProperty("company_name")] public string CompanyName { get; set; }
        [JsonProperty("email")] public string Email { get; set; }
        [JsonProperty("seats")] public int? Seats { get; set; }
        [JsonProperty("expires_at")] public string ExpiresAt { get; set; }
        [JsonProperty("enabled")] public bool Enabled { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        [JsonProperty("members")] public int Members { get; set; }
        [JsonProperty("members_joined")] public int MembersJoined { get; set; }
        [JsonProperty("last_seen")] public string LastSeen { get; set; }
        [JsonProperty("storage_bytes")] public long StorageBytes { get; set; }
        [JsonProperty("sold_keys")] public int SoldKeys { get; set; }
        [JsonProperty("last_sale")] public string LastSale { get; set; }

        [JsonIgnore] public string Customer => string.IsNullOrWhiteSpace(CompanyName) ? "(client sans nom) " + LicenseKey : CompanyName;
        [JsonIgnore] public string SeatsDisplay => Members + " / " + (Seats ?? 0);
        [JsonIgnore] public string ExpiryDisplay => OnlineText.AlgiersDay(ExpiresAt) ?? "—";
        [JsonIgnore] public bool IsSuspended => Status == "suspended";
        [JsonIgnore] public bool IsRunning => Status == "active" || Status == "soon";
        [JsonIgnore] public string StatusDisplay
        {
            get
            {
                switch (Status)
                {
                    case "active": return "Actif";
                    case "soon": return "Expire bientôt (" + DaysLeft + " j)";
                    case "expired": return "Expiré";
                    case "suspended": return "Suspendu";
                    default: return Status ?? "—";
                }
            }
        }
        [JsonIgnore] public int DaysLeft =>
            DateTimeOffset.TryParse(ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset d)
                ? Math.Max(0, (int)Math.Ceiling((d - DateTimeOffset.UtcNow).TotalDays)) : 0;
        [JsonIgnore] public string LastSeenDisplay => string.IsNullOrEmpty(LastSeen) ? "jamais" : Dates.DateTime(LastSeen);
        [JsonIgnore] public string StorageDisplay => OnlineText.Size(StorageBytes);
    }

    /// <summary>1.66.0 — one online key that was made (admin_online_keys, migration 0017).</summary>
    public sealed class OnlineKeyRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("key_code")] public string KeyCode { get; set; }
        [JsonProperty("seats")] public int? Seats { get; set; }
        [JsonProperty("months")] public int? Months { get; set; }
        [JsonProperty("created_at")] public string CreatedAt { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        [JsonProperty("on_demand")] public bool OnDemand { get; set; }
        [JsonProperty("company_name")] public string CompanyName { get; set; }
        [JsonProperty("license_key")] public string LicenseKey { get; set; }
        [JsonProperty("used_at")] public string UsedAt { get; set; }
        [JsonProperty("expires_at")] public string ExpiresAt { get; set; }

        [JsonIgnore] public bool IsUnused => Status == "unused";
        [JsonIgnore] public string MonthsDisplay => Months == null ? "—" : Months + " mois";
        [JsonIgnore] public string CreatedDisplay => OnlineText.AlgiersDay(CreatedAt) ?? "—";
        [JsonIgnore] public string WhoDisplay
        {
            get
            {
                string who = string.IsNullOrWhiteSpace(CompanyName) ? LicenseKey : CompanyName;
                if (Status == "used") return who;
                if (Status == "unused") return OnDemand ? "Pas encore utilisée" : "Pas encore utilisée (faite pour " + who + ")";
                return "Annulée";
            }
        }
        [JsonIgnore] public string UsedDisplay => OnlineText.AlgiersDay(UsedAt) ?? string.Empty;
        [JsonIgnore] public string ExpiresDisplay => Status == "used" ? OnlineText.AlgiersDay(ExpiresAt) ?? "—" : string.Empty;
    }

    /// <summary>One online PC of a customer (admin_online_members). The server never knows its user's name.</summary>
    public sealed class OnlineMemberRow
    {
        [JsonProperty("place")] public int Place { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        [JsonProperty("switched_on")] public string SwitchedOn { get; set; }
        [JsonProperty("last_seen")] public string LastSeen { get; set; }
        [JsonProperty("copy_bytes")] public long CopyBytes { get; set; }

        [JsonIgnore] public string PlaceDisplay => "Place " + Place;
        [JsonIgnore] public string StatusDisplay => Status == "active" ? "PC relié" : Status == "waiting" ? "Attend l'accord du bureau" : "Code pas encore utilisé";
        [JsonIgnore] public string SwitchedOnDisplay => Dates.DateTime(SwitchedOn);
        [JsonIgnore] public string LastSeenDisplay => string.IsNullOrEmpty(LastSeen) ? "jamais" : Dates.DateTime(LastSeen);
        [JsonIgnore] public string CopyDisplay => OnlineText.Size(CopyBytes);
    }

    /// <summary>The month's measured use of the online layer (admin_online_usage).</summary>
    public sealed class OnlineUsageRow
    {
        [JsonProperty("month")] public string Month { get; set; }
        [JsonProperty("calls")] public long Calls { get; set; }
        [JsonProperty("bytes_in")] public long BytesIn { get; set; }
        [JsonProperty("online_bytes")] public long OnlineBytes { get; set; }
        [JsonProperty("database_bytes")] public long DatabaseBytes { get; set; }
        [JsonProperty("workspaces")] public int Workspaces { get; set; }
        [JsonProperty("members")] public int Members { get; set; }
        [JsonProperty("counted_since")] public string CountedSince { get; set; }
    }

    /// <summary>One recorded action on a customer's online subscription (audit_log).</summary>
    public sealed class OnlineHistoryRow
    {
        [JsonProperty("action")] public string Action { get; set; }
        [JsonProperty("admin_email")] public string AdminEmail { get; set; }
        [JsonProperty("created_at")] public string CreatedAt { get; set; }
        [JsonProperty("details")] public JToken Details { get; set; }

        [JsonIgnore] public string When => Dates.DateTime(CreatedAt);
        [JsonIgnore] public string Who => string.IsNullOrEmpty(AdminEmail) ? "le client" : AdminEmail;
        [JsonIgnore] public bool IsOnline => Action != null && (Action.StartsWith("online.", StringComparison.Ordinal) || (string)Details?["module"] == "online");
        [JsonIgnore] public string What
        {
            get
            {
                string seats = (string)Details?["seats"], months = (string)Details?["months"];
                switch (Action)
                {
                    case "module_key.generate": return "Clé créée : " + seats + " utilisateur(s), " + months + " mois";
                    case "module.activate" when Details != null && Details["key_seats"] != null:
                        return "Clé tapée par le client : +" + (string)Details["key_seats"] + " siège(s), maintenant " + seats + " en tout, première fin le " + (OnlineText.AlgiersDay((string)Details?["expires_at"]) ?? "—");
                    case "module.activate": return "Clé tapée par le client : " + seats + " utilisateur(s), jusqu'au " + (OnlineText.AlgiersDay((string)Details?["expires_at"]) ?? "—");
                    case "online.seats": return "Places ajoutées : " + (string)Details?["from"] + " → " + (string)Details?["to"] + " (fin inchangée : " + (OnlineText.AlgiersDay((string)Details?["expires_at"]) ?? "—") + ")";
                    case "online.suspend": return "Suspendu (" + seats + " place(s))";
                    case "online.resume": return "Repris (" + seats + " place(s))";
                    default: return Action;
                }
            }
        }
    }

    public sealed class OnlineAlert
    {
        public OnlineAlert(string text, IList<OnlineSubscriptionRow> customers) { Text = text; Customers = customers; }
        public string Text { get; }
        public IList<OnlineSubscriptionRow> Customers { get; }
    }

    public static class OnlineText
    {
        /// <summary>Price of one online user for one year, in dinars (the owner's price list).</summary>
        public const int PricePerSeatYear = 2000; // 1.66.0 (was 1 500)
        /// <summary>Supabase Free plan limits the online layer uses (checked 2026-12-10): Edge Function calls / month, database size.</summary>
        public const long FreeCalls = 500000, FreeDatabaseBytes = 500L * 1024 * 1024;

        /// <summary>The Algiers calendar day of an end date (23:59:59 Algiers is stored as 22:59:59 UTC).</summary>
        public static string AlgiersDay(string iso) =>
            DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset d)
                ? d.ToUniversalTime().AddHours(1).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : null;

        public static string Size(long bytes)
        {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            if (bytes < 1024) return bytes + " o";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", fr) + " Ko";
            return (bytes / 1024.0 / 1024.0).ToString("0.#", fr) + " Mo";
        }

        private static string Names(IEnumerable<OnlineSubscriptionRow> rows) => string.Join(", ", rows.Select(r => r.Customer));

        /// <summary>
        /// The warnings, only when there is something to say: subscriptions ending within 30 days, ended, suspended.
        /// Shown at the top of « Abonnements en ligne » and on the dashboard.
        /// </summary>
        public static List<OnlineAlert> Alerts(IEnumerable<OnlineSubscriptionRow> rows)
        {
            var list = new List<OnlineAlert>();
            OnlineSubscriptionRow[] all = rows?.ToArray() ?? new OnlineSubscriptionRow[0];
            OnlineSubscriptionRow[] soon = all.Where(r => r.Status == "soon").OrderBy(r => r.ExpiresAt).ToArray();
            OnlineSubscriptionRow[] ended = all.Where(r => r.Status == "expired").OrderByDescending(r => r.ExpiresAt).ToArray();
            OnlineSubscriptionRow[] suspended = all.Where(r => r.Status == "suspended").ToArray();
            if (soon.Length > 0) list.Add(new OnlineAlert(soon.Length + (soon.Length == 1 ? " abonnement expire" : " abonnements expirent") + " dans les 30 jours :", soon));
            if (ended.Length > 0) list.Add(new OnlineAlert(ended.Length + (ended.Length == 1 ? " abonnement a expiré" : " abonnements ont expiré") + " :", ended));
            if (suspended.Length > 0) list.Add(new OnlineAlert(suspended.Length + (suspended.Length == 1 ? " abonnement est suspendu" : " abonnements sont suspendus") + " :", suspended));
            return list;
        }

        /// <summary>
        /// One line: what the online layer used this month on the real server, what it costs, and what is charged.
        /// </summary>
        public static string CostLine(OnlineUsageRow u, IEnumerable<OnlineSubscriptionRow> rows)
        {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            int paidSeats = rows?.Where(r => r.IsRunning).Sum(r => r.Seats ?? 0) ?? 0;
            int perMonth = paidSeats * PricePerSeatYear / 12;
            string calls = u == null ? "?" : u.Calls.ToString("N0", fr);
            string callsPct = u == null ? "?" : (100.0 * u.Calls / FreeCalls).ToString("0.##", fr);
            string dbPct = u == null ? "?" : (100.0 * u.DatabaseBytes / FreeDatabaseBytes).ToString("0.#", fr);
            return "Ce mois : " + calls + " appels serveur (" + callsPct + " % des " + FreeCalls.ToString("N0", fr) + " gratuits)"
                 + " · base " + (u == null ? "?" : Size(u.DatabaseBytes)) + " (" + dbPct + " % des 500 Mo gratuits), dont en ligne " + (u == null ? "?" : Size(u.OnlineBytes))
                 + " · coût serveur : 0 DA (plan gratuit Supabase ; au-delà : plan Pro 25 $/mois)"
                 + " · facturé : " + paidSeats + " place(s) × " + PricePerSeatYear.ToString("N0", fr) + " DA/an = " + perMonth.ToString("N0", fr) + " DA/mois."
                 + " Non mesuré ici : la ligne ouverte (Realtime) et le trafic sortant (tableau de bord Supabase, « Usage »). Appels comptés depuis le 10/12/2026.";
        }
    }
}
