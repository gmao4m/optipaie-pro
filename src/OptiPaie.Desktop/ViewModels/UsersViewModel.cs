using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>A role option with a French label (for the role combo).</summary>
    public sealed class RoleOption
    {
        public RoleOption(UserRole value, string label) { Value = value; Label = label; }
        public UserRole Value { get; }
        public string Label { get; }
        public override string ToString() => Label;
    }

    /// <summary>One user row in the management list.</summary>
    public sealed class UserRowViewModel
    {
        public UserRowViewModel(User user, string roleLabel, string activeLabel, UsersViewModel owner, OptiPaie.Services.Online.OnlineUser online)
        {
            _owner = owner;
            _online = online;
            CopyCommand = new RelayCommand(() => System.Windows.Clipboard.SetText(_online.Code));
            ResetCommand = new RelayCommand(() => _owner.ResetDevice(this));
            RevokeCommand = new RelayCommand(() => IsOnline = false);
            DeleteCommand = new RelayCommand(() => { _owner.Selected = this; _owner.DeleteCommand.Execute(null); });
            User = user;
            RoleLabel = roleLabel;
            ActiveLabel = activeLabel;
        }

        public User User { get; }
        public long Id => User.Id;
        public string Username => User.Username;
        public string FullName => User.FullName;
        public string RoleLabel { get; }
        public string Department => User.Department;
        public string ActiveLabel { get; }

        // 1.54.0 - the online option: one switch, and on the same row his code, his PC and the three controls.
        private readonly UsersViewModel _owner;
        private readonly OptiPaie.Services.Online.OnlineUser _online;

        public bool IsOnline { get => _online != null; set => _owner.SetOnline(this, value); }
        public string Code => _online?.Code;
        public string Pc => _online == null ? null : _online.Pc == null || _online.Asking != null ? _owner.Text("Online_NotJoined")
            : _online.Pc + " · " + (_online.LastSeenUtc.HasValue
                ? string.Format(_owner.Text("Online_LastSeen"), _online.LastSeenUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture))
                : _owner.Text("Online_NotJoined"));
        public ICommand CopyCommand { get; }
        public ICommand ResetCommand { get; }
        public ICommand RevokeCommand { get; }
        public ICommand DeleteCommand { get; }
    }

    /// <summary>
    /// Admin screen: create/manage local users and switch the login gate on/off. Passwords
    /// go straight to the hashing service; nothing here touches payroll.
    /// </summary>
    public sealed class UsersViewModel : ObservableObject
    {
        private readonly AppServices _services;

        private UserRowViewModel _selected;
        private string _newUsername = string.Empty;
        private string _newFullName = string.Empty;
        private string _newDepartment = string.Empty;
        private RoleOption _newRole;
        private string _statusMessage = string.Empty;

        public UsersViewModel(AppServices services)
        {
            _services = services;

            Roles.Add(new RoleOption(UserRole.Admin, L("Role_Admin")));
            Roles.Add(new RoleOption(UserRole.Hr, L("Role_Hr")));
            Roles.Add(new RoleOption(UserRole.Payroll, L("Role_Payroll")));
            Roles.Add(new RoleOption(UserRole.Accountant, L("Role_Accountant")));
            Roles.Add(new RoleOption(UserRole.ReadOnly, L("Role_ReadOnly")));
            // 1.60.0: only the owner may create an administrator. An administrator who signed in got a form that
            // started on « Administrateur » and was refused every time; for him the form starts on the next role.
            OptiPaie.Core.Security.IAccessContext who = services.Authorization;
            bool owner = who == null || !who.IsEnforced || who.IsOwner;
            _newRole = owner ? Roles[0] : Roles[1];

            AddCommand = new RelayCommand(Add);
            DeleteCommand = new RelayCommand(Delete, () => _selected != null);
            ToggleActiveCommand = new RelayCommand(ToggleActive, () => _selected != null);
            ApplyRoleCommand = new RelayCommand(ApplyRole, () => _selected != null && _newRole != null);
            ResetPasswordCommand = new RelayCommand(ResetPassword, () => _selected != null);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());

            Refresh();
        }

        public Action RequestClose { get; set; }

        public ObservableCollection<UserRowViewModel> Users { get; } = new ObservableCollection<UserRowViewModel>();
        public ObservableCollection<RoleOption> Roles { get; } = new ObservableCollection<RoleOption>();

        public UserRowViewModel Selected { get => _selected; set => Set(ref _selected, value); }

        public string NewUsername { get => _newUsername; set => Set(ref _newUsername, value); }
        public string NewFullName { get => _newFullName; set => Set(ref _newFullName, value); }
        /// <summary>
        /// 1.60.0: the password is read from the field itself at the moment the button is pressed (set by the window).
        /// Before, a bound copy was used; it was never filled (the helper only started listening after a change from
        /// its empty start), so every new user and every reset was refused as « too short ».
        /// </summary>
        public System.Func<string> PasswordAccessor { get; set; }

        /// <summary>Empties the password field after a successful save (set by the window).</summary>
        public System.Action ClearPassword { get; set; }

        private string TypedPassword() => PasswordAccessor?.Invoke() ?? string.Empty;
        public string NewDepartment { get => _newDepartment; set => Set(ref _newDepartment, value); }
        public RoleOption NewRole { get => _newRole; set => Set(ref _newRole, value); }

        public bool LoginEnabled
        {
            get => _services.Users.IsLoginEnabled();
            set
            {
                // Never enable the login gate without an active administrator — that would raise
                // a login screen no one can pass (a client locked out of their own app).
                if (value && !_services.Users.HasActiveAdmin())
                {
                    Dialogs.Info(L("Users_NeedAdminToEnable"));
                    Raise(nameof(LoginEnabled));
                    return;
                }
                _services.Users.SetLoginEnabled(value);
                (_services.Authorization as OptiPaie.Desktop.Composition.SessionAccessContext)?.Refresh(); // 1.73.0: no remembered answer
                Raise(nameof(LoginEnabled));
                StatusMessage = L(value ? "Users_LoginOn" : "Users_LoginOff");
            }
        }

        /// <summary>The login gate can only be enabled when at least one active administrator exists.</summary>
        public bool CanEnableLogin => _services.Users.HasActiveAdmin();

        /// <summary>Permanent reason shown next to the toggle when it cannot be enabled (empty otherwise).</summary>
        public string LoginGateHint => CanEnableLogin ? string.Empty : L("Users_NeedAdminToEnable");

        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public ICommand AddCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand ToggleActiveCommand { get; }
        /// <summary>1.69.0: gives the selected user the role chosen in the form (restrict, or give everything back).</summary>
        public ICommand ApplyRoleCommand { get; }
        public ICommand ResetPasswordCommand { get; }
        public ICommand CloseCommand { get; }

        public void Refresh()
        {
            Users.Clear();
            foreach (User u in _services.Users.GetAll())
            {
                string role = L(RoleLabelKey(u.Role));
                string active = L(u.IsActive ? "State_Active" : "State_Inactive");
                Users.Add(new UserRowViewModel(u, role, active, this, _services.OnlineHost?.Users.FirstOrDefault(x => x.UserId == u.Id)));
            }
            StatusMessage = Users.Count + " " + L("Users_CountSuffix");

            // The login-gate guard depends on whether an active admin exists — refresh it.
            Raise(nameof(CanEnableLogin));
            Raise(nameof(LoginGateHint));
            Raise(nameof(LoginEnabled));
            Raise(nameof(SubscriptionEnded));
            Raise(nameof(SeatsLine));
            Raise(nameof(ShowSubscription));
            Raise(nameof(KeyButton));
            Raise(nameof(OnlineRows));
            Raise(nameof(HasOnlineRows));
        }

        /// <summary>1.61.0: the online users and their codes, in a card ABOVE the list (it used to open under the last row).</summary>
        public System.Collections.Generic.List<UserRowViewModel> OnlineRows => Users.Where(u => u.IsOnline).ToList();

        public bool HasOnlineRows => CanBeOnline && Users.Any(u => u.IsOnline);

        // ------------------------------------------------------------------ 1.54.0, online users

        /// <summary>The switch exists on the administrator's PC only.</summary>
        public bool CanBeOnline => _services.OnlineHost != null;

        /// <summary>The subscription ended: the online users only read until it is renewed. This PC is not concerned.</summary>
        /// <summary>1.55.0: the key may be entered now (ended, 30 days before the end, or every place taken).</summary>
        public bool SubscriptionEnded => OnlineUi.KeyUseful(_services.OnlineHost);

        /// <summary>1.55.0, the one line: « Utilisateurs en ligne : 2 sur 3 · jusqu'au 05/12/2027 ». Empty = hidden.</summary>
        public string SeatsLine => OnlineUi.SeatsLine(_services);

        /// <summary>The line of the subscription and its key button. 1.66.0: always on the administrator's PC, a key may be typed any day.</summary>
        public bool ShowSubscription => CanBeOnline;

        /// <summary>« J'ai une clé en ligne » until he has places, then « Renouveler ou ajouter des places ».</summary>
        public string KeyButton => L(SeatsLine.Length > 0 || SubscriptionEnded ? "Online_Renew" : "Online_EnterKey");

        /// <summary>1.68.0 « Synchronisation »: who is connected, what waits, the decisions, the bin, the months handed over.</summary>
        public ICommand SyncCommand => new RelayCommand(() => Dialogs.ShowSync(_services));

        public ICommand RenewCommand => new RelayCommand(async () =>
        {
            if (string.IsNullOrWhiteSpace(_services.Licensing.Current.LicenseKey)) { Dialogs.Info(L("Online_Err_license_inactive")); return; }
            await OnlineUi.Try(_services, async () => { if (await OnlineUi.Subscribe(_services)) _services.OnlineHost.Retry(); });
            Refresh();
        });

        public string Text(string key) => L(key);

        public async void SetOnline(UserRowViewModel row, bool on)
        {
            if (on)
            {
                // 1.61.0: the code opens at once in its own window, large, with « Copier »: it is the one thing he needs.
                if (await OnlineUi.TurnOn(_services, row.Id))
                {
                    OptiPaie.Services.Online.OnlineUser u = _services.OnlineHost?.Users.FirstOrDefault(x => x.UserId == row.Id);
                    if (u != null) Dialogs.ShowJoinCode(string.IsNullOrWhiteSpace(row.FullName) ? row.Username : row.FullName, u.Code, row.Username);
                }
            }
            else if (Dialogs.Confirm(string.Format(L("Online_RevokeAsk"), row.Username)))
                await OnlineUi.Try(_services, () => _services.OnlineHost.Remove(row.Id));
            Refresh();
        }

        public async void ResetDevice(UserRowViewModel row)
        {
            if (!Dialogs.Confirm(string.Format(L("Online_ResetAsk"), row.Username))) return;
            await OnlineUi.Try(_services, () => _services.OnlineHost.ResetDevice(row.Id));
            Refresh();
        }

        private string L(string key) => _services.Localization.GetString(key);

        private static string RoleLabelKey(UserRole role)
        {
            switch (role)
            {
                case UserRole.Admin: return "Role_Admin";
                case UserRole.Payroll: return "Role_Payroll";
                case UserRole.Accountant: return "Role_Accountant";
                case UserRole.ReadOnly: return "Role_ReadOnly";
                default: return "Role_Hr"; // Hr (and its Manager alias)
            }
        }

        private string Err(Result r) => Localization.ResultText.Localize(_services.Localization, r.Error, r.ErrorCode);

        private void Add()
        {
            Result<long> r = _services.Users.Create(_newUsername, _newFullName, TypedPassword(), _newRole.Value, _newDepartment, mustChangePassword: true); // 1.61.0: he chooses his own at first sign-in
            if (r.IsFailure) { Dialogs.Error(Err(r)); return; }
            (_services.Authorization as OptiPaie.Desktop.Composition.SessionAccessContext)?.Refresh(); // 1.73.0: no remembered answer

            NewUsername = NewFullName = NewDepartment = string.Empty;
            ClearPassword?.Invoke();
            Refresh();
            StatusMessage = L("Users_Created");
        }

        private void Delete()
        {
            if (!Dialogs.Confirm(L("Users_DeleteConfirm"))) return;
            Result r = _services.Users.Delete(_selected.Id);
            if (r.IsFailure) { Dialogs.Error(Err(r)); return; }
            Refresh(); // an online user's access ends with his account, at the next connection at the latest
        }

        /// <summary>
        /// 1.69.0: the owner's one switch per user. Every user starts with everything the owner gives him; here he takes
        /// rights away (or gives them back). Only the owner may make someone an administrator (the service refuses others).
        /// </summary>
        private void ApplyRole()
        {
            User u = _services.Users.Get(_selected.Id);
            if (u == null || _newRole == null || u.Role == _newRole.Value) return;
            u.Role = _newRole.Value;
            Result r = _services.Users.Update(u);
            if (r.IsFailure) { Dialogs.Error(Err(r)); return; }
            StatusMessage = string.Format(L("Users_RoleApplied"), u.Username, _newRole.Label);
            Refresh();
        }

        private void ToggleActive()
        {
            User u = _services.Users.Get(_selected.Id);
            if (u == null) return;
            u.IsActive = !u.IsActive;
            Result r = _services.Users.Update(u);
            if (r.IsFailure) { Dialogs.Error(Err(r)); return; }
            Refresh();
        }

        private void ResetPassword()
        {
            // Reuses the "initial password" field as the new password for the selected user.
            string typed = TypedPassword();
            if (string.IsNullOrEmpty(typed))
            {
                Dialogs.Info(L("Users_ResetPasswordHint"));
                return;
            }

            // Administrator reset: the user must replace this temporary password at next login.
            Result r = _services.Users.ChangePassword(_selected.Id, typed, mustChangePassword: true);
            if (r.IsFailure) { Dialogs.Error(Err(r)); return; }

            ClearPassword?.Invoke();
            StatusMessage = L("Users_PasswordReset");
        }
    }
}
