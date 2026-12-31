using System.Windows;
using System.Windows.Input;

namespace TimeBackup;

partial class HelpWindow : Window
{
    public HelpWindow()=>InitializeComponent();
    void HelpKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){e.Handled=true;Close();}
    }
}
