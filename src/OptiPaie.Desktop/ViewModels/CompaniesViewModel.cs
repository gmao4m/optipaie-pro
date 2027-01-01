using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>Companies module: searchable list + profile, with add/edit/delete.</summary>
    public sealed class CompaniesViewModel : ObservableObject, IActivable
    {
        private readonly AppServices _services;
        private readonly List<Company> _all = new List<Company>();

        private Company _selected;
        private string _search = string.Empty;

        /// <summary>1.73.0 — « N filtres actifs — Effacer », the same on every list.</summary>
        public OptiPaie.Desktop.Mvvm.FilterState FilterBar { get; private set; }

        public CompaniesViewModel(AppServices services)
        {
            FilterBar = new OptiPaie.Desktop.Mvvm.FilterState(this, () => string.IsNullOrWhiteSpace(Search) ? 0 : 1, () => Search = string.Empty, nameof(Search));

            _services = services;
            Companies = new ObservableCollection<Company>();

            NewCommand = new RelayCommand(New);
            EditCommand = new RelayCommand(Edit);
            DeleteCommand = new RelayCommand(Delete);
        }

        public ObservableCollection<Company> Companies { get; }

        public Company SelectedCompany
        {
            get => _selected;
            set { if (Set(ref _selected, value)) Raise(nameof(HasSelection)); }
        }

        public bool HasSelection => _selected != null;

        public string Search
        {
            get => _search;
            set { if (Set(ref _search, value)) ApplyFilter(); }
        }

        public ICommand NewCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand DeleteCommand { get; }

        public void OnActivated() => LoadCompanies();

        private void LoadCompanies()
        {
            long? keepId = _selected?.Id;

            _all.Clear();
            _all.AddRange(_services.Companies.GetAll());
            ApplyFilter();

            if (keepId.HasValue)
            {
                SelectedCompany = Companies.FirstOrDefault(c => c.Id == keepId) ?? Companies.FirstOrDefault();
            }
        }

        private void ApplyFilter()
        {
            IEnumerable<Company> filtered = _all;
            if (!string.IsNullOrWhiteSpace(_search))
            {
                string q = _search.Trim().ToLowerInvariant();
                filtered = _all.Where(c =>
                    (c.NameFr ?? string.Empty).ToLowerInvariant().Contains(q)
                    || (c.NameAr ?? string.Empty).ToLowerInvariant().Contains(q)
                    || (c.Nif ?? string.Empty).ToLowerInvariant().Contains(q));
            }

            Companies.Clear();
            foreach (Company c in filtered)
            {
                Companies.Add(c);
            }

            if (SelectedCompany == null || Companies.All(c => c.Id != SelectedCompany.Id))
            {
                SelectedCompany = Companies.FirstOrDefault();
            }
        }

        /// <summary>
        /// Why a new company is refused. After a Multi → Mono downgrade the customer may already have several
        /// companies: they ALL stay accessible (nothing is hidden or deleted) — only creating another is blocked.
        /// </summary>
        public static string CompanyLimitMessage(int existingCompanies)
        {
            var t = OptiPaie.Desktop.Localization.TranslationSource.Instance;
            return existingCompanies > 1
                ? string.Format(System.Globalization.CultureInfo.InvariantCulture, t["License_CompanyLimitDowngraded"], existingCompanies)
                : t["License_CompanyLimitReached"];
        }

        private void New()
        {
            // Mono-société licenses (and the trial) allow a single company; adding
            // more needs a Multi-sociétés license. The first company is always allowed.
            int existing = _services.Companies.GetAll().Count;
            if (!_services.LicenseGate.CanAddCompany(existing))
            {
                Dialogs.Info(CompanyLimitMessage(existing),
                    OptiPaie.Desktop.Localization.TranslationSource.Instance["License_CompanyLimitTitle"]);
                return;
            }

            var company = new Company { Currency = "DZD" };
            if (Dialogs.ShowCompanyEditor(new CompanyEditViewModel(_services, company, true)))
            {
                LoadCompanies();
                _services.CompanyContext.Reload(); // a new company must appear in the header selector
            }
        }

        private void Edit()
        {
            if (SelectedCompany == null)
            {
                return;
            }

            Company full = _services.Companies.Get(SelectedCompany.Id);
            if (full == null)
            {
                return;
            }

            if (Dialogs.ShowCompanyEditor(new CompanyEditViewModel(_services, full, false)))
            {
                LoadCompanies();
                _services.CompanyContext.Reload(); // a rename of the active company must update the header
            }
        }

        private void Delete()
        {
            if (SelectedCompany == null)
            {
                return;
            }

            if (!Dialogs.Confirm(OptiPaie.Desktop.Localization.TranslationSource.Instance["Companies_DeleteConfirm"]))
            {
                return;
            }

            Result result = _services.Companies.Delete(SelectedCompany.Id);
            if (result.IsSuccess)
            {
                LoadCompanies();

                // Keep the shared active-company context in sync: never leave the header showing
                // a deleted company. If the ACTIVE company was the one removed, Reload re-points to
                // a remaining one (raising ActiveChanged → the shell rebuilds); if none remain, it
                // clears the selection and the rebuild routes back to the company gate.
                _services.CompanyContext.Reload();
            }
            else
            {
                Dialogs.Error(result.Error);
            }
        }
    }
}
