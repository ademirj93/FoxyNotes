using FoxyNotes.Application.Abstractions;
using FoxyNotes.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace FoxyNotes.Infrastructure.Persistence.Repositories;

internal sealed class PreferenceRepository : IPreferenceRepository
{
    private readonly FoxyNotesDbContext _dbContext;

    public PreferenceRepository(FoxyNotesDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<string?> GetValueAsync(string key, CancellationToken ct = default)
    {
        AppPreference? pref = await _dbContext.AppPreferences
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Key == key, ct)
            .ConfigureAwait(false);
        return pref?.Value;
    }

    public async Task SetValueAsync(string key, string value, DateTimeOffset now, CancellationToken ct = default)
    {
        AppPreference? existing = await _dbContext.AppPreferences
            .FirstOrDefaultAsync(p => p.Key == key, ct)
            .ConfigureAwait(false);

        if (existing is null)
        {
            await _dbContext.AppPreferences.AddAsync(AppPreference.Create(key, value, now), ct).ConfigureAwait(false);
        }
        else
        {
            existing.UpdateValue(value, now);
        }

        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
