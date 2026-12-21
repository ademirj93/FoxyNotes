using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Application.Services;
using FoxyNotes.CloudProviders.Configuration;
using FoxyNotes.CloudProviders.Providers;
using Microsoft.Extensions.DependencyInjection;

namespace FoxyNotes.CloudProviders;

public static class DependencyInjection
{
    public static IServiceCollection AddCloudProviders(
        this IServiceCollection services,
        CloudOAuthOptions? initialOptions = null)
    {
        services.AddSingleton<ICloudOAuthConfigurationProvider>(sp =>
            new CloudOAuthConfigurationProvider(
                sp.GetRequiredService<ISecureCredentialStore>(),
                initialOptions));

        services.AddSingleton<ICloudStorageProvider, GoogleDriveCloudStorageProvider>();
        services.AddSingleton<ICloudStorageProvider, DropboxCloudStorageProvider>();
        services.AddSingleton<ICloudStorageProvider, OneDriveCloudStorageProvider>();

        services.AddScoped<ICloudAccountService, CloudAccountService>();

        return services;
    }
}
