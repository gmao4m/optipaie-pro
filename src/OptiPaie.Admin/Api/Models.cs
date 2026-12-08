using Newtonsoft.Json;

namespace OptiPaie.Admin.Api
{
    // POCOs mapping the Supabase REST rows (snake_case). Only license metadata —
    // never any payroll/employee/company business data.

    public sealed class License
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("product_id")] public string ProductId { get; set; }
        [JsonProperty("license_key")] public string LicenseKey { get; set; }
        [JsonProperty("company_name")] public string CompanyName { get; set; }
        [JsonProperty("email")] public string Email { get; set; }
        [JsonProperty("phone")] public string Phone { get; set; }
        [JsonProperty("type")] public string Type { get; set; }
        [JsonProperty("status")] public string Status { get; set; }
        [JsonProperty("max_devices")] public int MaxDevices { get; set; }
        // Company scope: 1 = Mono-société, 0 = Multi-sociétés (unlimited). null/absent = Mono.
        [JsonProperty("max_companies")] public int? MaxCompanies { get; set; }
        [JsonProperty("expires_at")] public string ExpiresAt { get; set; }
        [JsonProperty("activated_at")] public string ActivatedAt { get; set; }
        [JsonProperty("app_version")] public string AppVersion { get; set; }
        [JsonProperty("created_at")] public string CreatedAt { get; set; }
        [JsonProperty("notes")] public string Notes { get; set; }

        [JsonIgnore] public string ExpiresDisplay => string.IsNullOrEmpty(ExpiresAt) ? "Permanente" : Dates.Short(ExpiresAt);
        [JsonIgnore] public string ActivatedDisplay => string.IsNullOrEmpty(ActivatedAt) ? "—" : Dates.Short(ActivatedAt);
        [JsonIgnore] public string VersionDisplay => string.IsNullOrEmpty(AppVersion) ? "—" : "v" + AppVersion;
        [JsonIgnore] public string ScopeDisplay =>
            MaxCompanies == 0 ? "Multi-sociétés" : (MaxCompanies.GetValueOrDefault(1) <= 1 ? "Mono-société" : MaxCompanies.Value + " sociétés");
        [JsonIgnore] public string CreatedDisplay => Dates.Short(CreatedAt);

        /// <summary>Duration/type as a plain French label (À vie / Annuel / …).</summary>
        [JsonIgnore]
        public string TypeDisplay
        {
            get
            {
                switch ((Type ?? string.Empty).Trim().ToLowerInvariant())
                {
                    case "lifetime": return "À vie";
                    case "annual": return "Annuel";
                    case "monthly": return "Mensuel";
                    case "trial": return "Essai";
                    case "demo": return "Démo";
                    case "enterprise": return "Entreprise";
                    default: return string.IsNullOrEmpty(Type) ? "—" : Type;
                }
            }
        }

        /// <summary>Server status as a plain French label.</summary>
        [JsonIgnore]
        public string StatusDisplay
        {
            get
            {
                switch ((Status ?? string.Empty).Trim().ToLowerInvariant())
                {
                    case "active": return "Active";
                    case "pending": return "En attente";
                    case "suspended": return "Suspendue";
                    case "revoked": return "Révoquée";
                    default: return string.IsNullOrEmpty(Status) ? "—" : Status;
                }
            }
        }

        /// <summary>True once the license has been activated by a customer (for row emphasis).</summary>
        [JsonIgnore] public bool IsActivated => !string.IsNullOrEmpty(ActivatedAt);
    }

    public sealed class Device
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("device_id")] public string DeviceId { get; set; }
        [JsonProperty("app_version")] public string AppVersion { get; set; }
        [JsonProperty("activated_at")] public string ActivatedAt { get; set; }
        [JsonProperty("last_seen_at")] public string LastSeenAt { get; set; }
        [JsonProperty("is_active")] public bool IsActive { get; set; }
        [JsonProperty("licenses")] public License License { get; set; }

        [JsonIgnore] public string LicenseKey => License != null ? License.LicenseKey : "—";
        [JsonIgnore] public string ActivatedDisplay => Dates.Short(ActivatedAt);
        [JsonIgnore] public string LastSeenDisplay => Dates.DateTime(LastSeenAt);
        [JsonIgnore] public string StatusDisplay => IsActive ? "actif" : "inactif";
    }

    public sealed class UpdateRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("version")] public string Version { get; set; }
        [JsonProperty("channel")] public string Channel { get; set; }
        [JsonProperty("mandatory")] public bool Mandatory { get; set; }
        [JsonProperty("release_notes")] public string ReleaseNotes { get; set; }
        [JsonProperty("package_url")] public string PackageUrl { get; set; }
        [JsonProperty("is_latest")] public bool IsLatest { get; set; }
        [JsonProperty("published_at")] public string PublishedAt { get; set; }

        [JsonIgnore] public string MandatoryDisplay => Mandatory ? "obligatoire" : "optionnelle";
        [JsonIgnore] public string LatestDisplay => IsLatest ? "★ latest" : "";
        [JsonIgnore] public string PublishedDisplay => Dates.Short(PublishedAt);
    }

    public sealed class AuditRow
    {
        [JsonProperty("id")] public string Id { get; set; }
        [JsonProperty("admin_email")] public string AdminEmail { get; set; }
        [JsonProperty("action")] public string Action { get; set; }
        [JsonProperty("company_name")] public string CompanyName { get; set; }
        [JsonProperty("license_key")] public string LicenseKey { get; set; }
        [JsonProperty("created_at")] public string CreatedAt { get; set; }

        [JsonIgnore] public string Actor => string.IsNullOrEmpty(AdminEmail) ? "système" : AdminEmail;
        [JsonIgnore] public string CreatedDisplay => Dates.DateTime(CreatedAt);
    }

    public sealed class Overview
    {
        [JsonProperty("total_licenses")] public int TotalLicenses { get; set; }
        [JsonProperty("active_licenses")] public int ActiveLicenses { get; set; }
        [JsonProperty("disabled_licenses")] public int DisabledLicenses { get; set; }
        [JsonProperty("expired_licenses")] public int ExpiredLicenses { get; set; }
        [JsonProperty("active_devices")] public int ActiveDevices { get; set; }
        [JsonProperty("new_this_month")] public int NewThisMonth { get; set; }
    }

}

namespace OptiPaie.Admin.Api
{
    /// <summary>1.58.0 — one fingerprint-device report a customer chose to send (admin_device_reports RPC).</summary>
    public sealed class DeviceReportRow
    {
        [JsonProperty("id")] public long Id { get; set; }
        [JsonProperty("report_id")] public string ReportId { get; set; }
        [JsonProperty("received_at")] public string ReceivedAt { get; set; }
        [JsonProperty("company_name")] public string CompanyName { get; set; }
        [JsonProperty("license_key")] public string LicenseKey { get; set; }
        [JsonProperty("device_id")] public string DeviceId { get; set; }
        [JsonProperty("app_version")] public string AppVersion { get; set; }
        [JsonProperty("kind")] public string Kind { get; set; }
        [JsonProperty("worked")] public bool Worked { get; set; }
        [JsonProperty("outcome")] public string Outcome { get; set; }
        [JsonProperty("model")] public string Model { get; set; }
        [JsonProperty("variant")] public string Variant { get; set; }
        [JsonProperty("report")] public Newtonsoft.Json.Linq.JToken Report { get; set; }

        [JsonIgnore] public string ReceivedDisplay => Dates.DateTime(ReceivedAt);
        [JsonIgnore] public string WorkedDisplay => Worked ? "✔ Réussi" : "✖ Échec";
        [JsonIgnore] public string ModelDisplay => string.IsNullOrEmpty(Model) ? "(modèle inconnu)" : Model;
        [JsonIgnore] public string VariantDisplay => string.IsNullOrEmpty(Variant) ? "—" : Variant;
        [JsonIgnore] public string CustomerDisplay => string.IsNullOrEmpty(CompanyName) ? "(sans licence)" : CompanyName;
        [JsonIgnore] public string KindDisplay
        {
            get
            {
                switch (Kind)
                {
                    case "search": return "Recherche";
                    case "address": return "Adresse tapée";
                    case "read": return "Lecture";
                    case "clock": return "Mise à l'heure";
                    case "file": return "Fichier USB";
                    default: return Kind ?? "—";
                }
            }
        }
        [JsonIgnore] public string Detail => Report == null ? string.Empty : Report.ToString(Formatting.Indented);
    }
}
