using System.Windows;

namespace Evoworks.Control
{
    public partial class ConfirmDialog : Window
    {
        public ConfirmDialog(Window owner, string eyebrow, string title, string heading, string details, string safetyNote, string confirmText)
        {
            InitializeComponent();
            Owner = owner;
            DialogEyebrow.Text = eyebrow;
            DialogTitle.Text = title;
            DialogHeading.Text = heading;
            DialogDetails.Text = details;
            DialogSafetyNote.Text = safetyNote;
            ConfirmButton.Content = confirmText;
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
