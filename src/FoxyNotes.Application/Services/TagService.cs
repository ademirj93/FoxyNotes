using FoxyNotes.Application.Abstractions;
using FoxyNotes.Application.Models;
using FoxyNotes.Domain.Common;
using FoxyNotes.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace FoxyNotes.Application.Services;

public interface ITagService
{
    Task<IReadOnlyList<TagSummaryDto>> GetTagsAsync(CancellationToken ct = default);
    Task<TagSummaryDto> CreateTagAsync(
        string name,
        string? colorHex = null,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        CancellationToken ct = default);
    Task<TagSummaryDto> UpdateTagAsync(
        Guid tagId,
        string name,
        string colorHex,
        string iconKey,
        IconType iconType,
        CancellationToken ct = default);
    Task DeleteTagAsync(Guid tagId, CancellationToken ct = default);
}

public sealed class TagService : ITagService
{
    private readonly ITagRepository _tagRepository;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<TagService> _logger;

    public TagService(
        ITagRepository tagRepository,
        IDateTimeProvider clock,
        ILogger<TagService> logger)
    {
        _tagRepository = tagRepository;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IReadOnlyList<TagSummaryDto>> GetTagsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<Tag> tags = await _tagRepository.GetAllAsync(ct).ConfigureAwait(false);
        IReadOnlyDictionary<Guid, int> counts = await _tagRepository.GetActiveNoteCountsAsync(ct).ConfigureAwait(false);

        return tags
            .Select(t => new TagSummaryDto(
                t.Id,
                t.Name,
                t.ColorHex,
                t.IconKey,
                t.IconType,
                counts.GetValueOrDefault(t.Id, 0)))
            .ToList();
    }

    public async Task<TagSummaryDto> CreateTagAsync(
        string name,
        string? colorHex = null,
        string? iconKey = null,
        IconType iconType = IconType.Emoji,
        CancellationToken ct = default)
    {
        Tag? existing = await _tagRepository.GetByNameAsync(name, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            throw new DomainException($"A tag '{existing.Name}' já existe.");
        }

        var tag = Tag.Create(name, _clock.UtcNow, colorHex, iconKey, iconType);
        await _tagRepository.AddAsync(tag, ct).ConfigureAwait(false);
        await _tagRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        _logger.LogInformation("Created tag {TagId}", tag.Id);
        return new TagSummaryDto(tag.Id, tag.Name, tag.ColorHex, tag.IconKey, tag.IconType, 0);
    }

    public async Task<TagSummaryDto> UpdateTagAsync(
        Guid tagId,
        string name,
        string colorHex,
        string iconKey,
        IconType iconType,
        CancellationToken ct = default)
    {
        Tag tag = await _tagRepository.GetByIdAsync(tagId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Tag '{tagId}' was not found.");

        Tag? duplicate = await _tagRepository.GetByNameAsync(name, ct).ConfigureAwait(false);
        if (duplicate is not null && duplicate.Id != tagId)
        {
            throw new DomainException($"Já existe outra tag com o nome '{duplicate.Name}'.");
        }

        tag.Update(name, colorHex, iconKey, iconType, _clock.UtcNow);
        await _tagRepository.SaveChangesAsync(ct).ConfigureAwait(false);

        IReadOnlyDictionary<Guid, int> counts = await _tagRepository.GetActiveNoteCountsAsync(ct).ConfigureAwait(false);
        return new TagSummaryDto(
            tag.Id,
            tag.Name,
            tag.ColorHex,
            tag.IconKey,
            tag.IconType,
            counts.GetValueOrDefault(tag.Id, 0));
    }

    public async Task DeleteTagAsync(Guid tagId, CancellationToken ct = default)
    {
        Tag tag = await _tagRepository.GetByIdAsync(tagId, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Tag '{tagId}' was not found.");

        IReadOnlyList<NoteTag> links = await _tagRepository.GetActiveNoteTagsByTagIdAsync(tagId, ct).ConfigureAwait(false);
        DateTimeOffset now = _clock.UtcNow;

        await _tagRepository.ExecuteInTransactionAsync(async token =>
        {
            foreach (NoteTag link in links)
            {
                link.SoftDelete(now);
            }

            tag.SoftDelete(now);
            await _tagRepository.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        _logger.LogInformation("Soft-deleted tag {TagId} and {LinkCount} note associations", tagId, links.Count);
    }
}
