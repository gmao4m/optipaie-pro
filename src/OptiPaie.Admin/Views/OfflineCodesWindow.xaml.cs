using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using OptiPaie.Admin.Common;

namespace OptiPaie.Admin.Views
{
    /// <summary>
    /// 1.56.0 — the offline code tool (no server, no sign-in). Every action is local to this PC.
    /// The key itself is never displayed: only its state, codes made with it, and passphrase-locked backups.
    /// </summary>
    public partial class OfflineCodesWindow : Window
    {
        public OfflineCodesWindow()
        {
            InitializeComponent();
            ShowKeyState();
        }

        private void ShowKeyState()
        {
            bool has = OfflineCodes.HasKey;
            bool matches = has && OfflineCodes.KeyMatchesProgram;
            MakeButton.IsEnabled = matches;
            if (matches)
            {
                KeyState.Text = "Présente sur ce PC, et reconnue par le logiciel des clients (version 1.56.0 et suivantes).";
                KeyState.Foreground = (Brush)FindResource("Ok");
            }
            else if (has)
            {
                KeyState.Text = "Une clé est présente sur ce PC mais ce n'est pas celle que le logiciel reconnaît. Restaurez la bonne sauvegarde.";
                KeyState.Foreground = (Brush)FindResource("Bad");
            }
            else
            {
                KeyState.Text = "Absente de ce PC. Restaurez-la depuis une de vos sauvegardes (bouton en bas).";
                KeyState.Foreground = (Brush)FindResource("Warn");
            }
        }

        private void Say(string text, bool bad)
        {
            Message.Text = text;
            Message.Foreground = (Brush)FindResource(bad ? "Bad" : "Ok");
        }

        private void Make_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CodeBox.Text = OfflineCodes.MakeCode(DeviceBox.Text, CompanyBox.Text, EmailBox.Text,
                    MultiRadio.IsChecked == true, YearRadio.IsChecked == true ? 12 : (int?)null);
                Say("Code prêt. Envoyez-le au client : il le colle dans « Code d'activation hors ligne ».", false);
            }
            catch (Exception ex)
            {
                CodeBox.Text = string.Empty;
                Say(ex.Message, true);
            }
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(CodeBox.Text)) return;
            try { Clipboard.SetText(CodeBox.Text); Say("Code copié.", false); }
            catch (Exception ex) { Say("Copie impossible : " + ex.Message, true); }
        }

        private void SaveCode_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(CodeBox.Text)) return;
            var dlg = new SaveFileDialog { FileName = "code-activation-" + (CompanyBox.Text ?? "client").Trim().Replace(' ', '-') + ".txt", Filter = "Texte (*.txt)|*.txt" };
            if (dlg.ShowDialog(this) != true) return;
            try { File.WriteAllText(dlg.FileName, CodeBox.Text); Say("Code enregistré : " + dlg.FileName, false); }
            catch (Exception ex) { Say(ex.Message, true); }
        }

        private void Backup_Click(object sender, RoutedEventArgs e)
        {
            if (Pass1.Password != Pass2.Password) { Say("Les deux phrases secrètes ne sont pas identiques.", true); return; }
            var dlg = new SaveFileDialog
            {
                FileName = "optipaie-cle-hors-ligne-" + DateTime.Now.ToString("yyyy-MM-dd") + ".sauvegarde",
                Filter = "Sauvegarde de clé (*.sauvegarde)|*.sauvegarde"
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                OfflineCodes.ExportBackup(dlg.FileName, Pass1.Password);
                Say("Sauvegarde faite et relue : " + dlg.FileName + ". Faites-en une deuxième à un autre endroit.", false);
            }
            catch (Exception ex)
            {
                Say(ex.Message, true);
            }
            finally
            {
                Pass1.Clear(); Pass2.Clear();
            }
        }

        private void Restore_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "Sauvegarde de clé (*.sauvegarde)|*.sauvegarde|Tous les fichiers|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                string pub = OfflineCodes.RestoreBackup(dlg.FileName, Pass1.Password);
                Say(string.Equals(pub, OfflineCodes.TrustedPublicKeyHex, StringComparison.OrdinalIgnoreCase)
                    ? "Clé restaurée sur ce PC. Vous pouvez à nouveau faire des codes."
                    : "Sauvegarde ouverte, mais ce n'est pas la clé que le logiciel reconnaît.", pub == null);
            }
            catch (Exception ex)
            {
                Say(ex.Message, true);
            }
            finally
            {
                Pass1.Clear(); Pass2.Clear();
                ShowKeyState();
            }
        }
    }
}
