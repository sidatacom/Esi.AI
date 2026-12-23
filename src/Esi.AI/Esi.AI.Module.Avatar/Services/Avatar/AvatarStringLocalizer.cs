using System.Collections;
using System.Globalization;
using System.Resources;
using Microsoft.Extensions.Localization;

namespace Esi.AI.Module.Avatar;

/// <summary>
/// Provides localized strings for the Avatar module resources.
/// </summary>
public sealed class AvatarStringLocalizer : IStringLocalizer<AvatarResources>
{
    private readonly ResourceManager _resourceManager = new(
        "Esi.AI.Module.Avatar.Resources.AvatarResources",
        typeof(AvatarResources).Assembly);

    /// <inheritdoc/>
    public LocalizedString this[string name]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            var value = _resourceManager.GetString(name, CultureInfo.CurrentUICulture);
            return new LocalizedString(name, value ?? name, value is null);
        }
    }

    /// <inheritdoc/>
    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(arguments);
            var format = _resourceManager.GetString(name, CultureInfo.CurrentUICulture);
            var value = format is null
                ? name
                : string.Format(CultureInfo.CurrentUICulture, format, arguments);
            return new LocalizedString(name, value, format is null);
        }
    }

    /// <inheritdoc/>
    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
    {
        var resourceSet = _resourceManager.GetResourceSet(
            CultureInfo.CurrentUICulture,
            createIfNotExists: true,
            tryParents: includeParentCultures);

        if (resourceSet is null)
        {
            yield break;
        }

        foreach (DictionaryEntry entry in resourceSet)
        {
            var name = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
            if (name is not null)
            {
                yield return new LocalizedString(
                    name,
                    Convert.ToString(entry.Value, CultureInfo.CurrentUICulture) ?? name,
                    resourceNotFound: false);
            }
        }
    }
}
