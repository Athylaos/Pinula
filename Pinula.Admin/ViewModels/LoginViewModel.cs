using System;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Pinula.Admin.Services;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.ViewModels;

public partial class LoginViewModel(IUserApiClient users) : ViewModelBase
{
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoginCommand))]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoginCommand))]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public event Action? LoggedIn;

    private bool CanLogin => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(Password);

    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task LoginAsync()
    {
        ErrorMessage = null;

        LoginResponse result = await users.LoginAsync(new UserLoginDto { Email = Email, Password = Password });
        if (!result.Successful)
        {
            ErrorMessage = ErrorMessages.For(result);
            return;
        }

        UserDisplayDto? user = await users.GetCurrentUserAsync();
        if (user?.Role != Roles.Admin)
        {
            await users.Logout();
            ErrorMessage = user is null ? "Could not load your account. Try again." : "This account is not an admin.";
            return;
        }

        Password = string.Empty;
        LoggedIn?.Invoke();
    }
}
