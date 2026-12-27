using System;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Pinula.Admin.Data;
using Pinula.Admin.Services;
using Pinula.Admin.ViewModels;
using Pinula.Admin.Views;

namespace Pinula.Admin;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json")
                .Build();

            ServiceProvider services = new ServiceCollection()
                .AddPinulaAdmin(configuration)
                .BuildServiceProvider();

            using (AdminDbContext db = services.GetRequiredService<IDbContextFactory<AdminDbContext>>().CreateDbContext())
                db.Database.Migrate();

            var viewModel = services.GetRequiredService<MainViewModel>();
            var window = new MainWindow { DataContext = viewModel };
            window.Opened += async (_, _) => await viewModel.InitializeAsync();

            desktop.MainWindow = window;
            desktop.Exit += (_, _) => services.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
