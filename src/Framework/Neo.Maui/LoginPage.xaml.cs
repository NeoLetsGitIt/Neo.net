using System.Globalization;
using Neo.App.Account;
using Neo.Core.Localization;

namespace Neo.Maui;

public partial class LoginPage : ViewModelPage<LoginViewModel>
{
    public LoginPage(LoginViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
        BrandLabel.Text = NeoText.Find(CultureInfo.CurrentUICulture, "app.brand") ?? AppInfo.Current.Name;
    }
}
