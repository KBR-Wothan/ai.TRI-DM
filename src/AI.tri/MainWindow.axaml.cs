using Avalonia.Controls;

namespace Aitri
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            Title = AppInfo.Title;
        }
    }
}
