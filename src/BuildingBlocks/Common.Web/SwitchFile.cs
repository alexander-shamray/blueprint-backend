using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;

namespace Common.Web;

/// <summary>A JSON file that reloads and contributes only the keys its caller admits (ADR-187).</summary>
/// <remarks>
/// Layered last, a general overlay would let whoever writes the ConfigMap override any setting (ADR-187). A key not
/// admitted is left out on every load rather than the file refused, so it never takes a working switch with it.
/// </remarks>
public static class SwitchFile
{
    /// <summary>Optional and followed while the host runs, as ADR-113 and ADR-119 decide.</summary>
    /// <remarks><paramref name="unreadKey"/> holds why the file cannot be read, for as long as a reload has kept the
    /// switches last read in its place (§13.5), and <paramref name="readKey"/> the path for as long as the file is
    /// there, for a caller that is not to take a removed file for an empty one.</remarks>
    public static IConfigurationBuilder AddSwitchFile(
        this IConfigurationBuilder configuration,
        string path,
        Func<string, bool> admits,
        string? unreadKey = null,
        string? readKey = null) =>
        configuration.Add(new Source(path, admits, unreadKey, readKey) { Optional = true, ReloadOnChange = true });

    /// <summary>The failed reloads nobody has reported yet, each handed out once.</summary>
    internal static IReadOnlyCollection<string> TakeFailures(IConfiguration configuration) =>
        configuration is IConfigurationRoot root
            ? [.. root.Providers.OfType<Provider>().Select(p => p.TakeFailure()).OfType<string>()]
            : [];

    private sealed class Source(string path, Func<string, bool> admits, string? unreadKey, string? readKey)
        : JsonConfigurationSource
    {
        /// <remarks>
        /// The file provider is resolved on each build, since a <see cref="ConfigurationManager"/> disposes the
        /// providers it built before.
        /// </remarks>
        public override IConfigurationProvider Build(IConfigurationBuilder builder)
        {
            Path = path;
            FileProvider = null;
            ResolveFileProvider();
            var watched = FileProvider as IDisposable;
            EnsureDefaults(builder);

            return new Provider(this, watched, path, admits, unreadKey, readKey);
        }
    }

    private sealed class Provider(
        JsonConfigurationSource source,
        IDisposable? watched,
        string path,
        Func<string, bool> admits,
        string? unreadKey,
        string? readKey)
        : JsonConfigurationProvider(source)
    {
        private bool _loaded;
        private string? _failure;
        private IDictionary<string, string?>? _kept;
        private string? _unreported;

        public string? TakeFailure() => Interlocked.Exchange(ref _unreported, null);

        /// <summary>The first load throws as any source's does, so a host does not start on a file it cannot
        /// read.</summary>
        public override void Load()
        {
            base.Load();
            _loaded = true;
        }

        public override void Load(Stream stream)
        {
            try
            {
                // Parsed apart and assigned once, since a read during a reload would see a key the filter has yet to
                // drop, or miss the one that says the file is there.
                Dictionary<string, string?> read = Parsed.From(stream).Where(pair => admits(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
                if (readKey is not null)
                    read[readKey] = path;
                Data = read;
            }
            catch (Exception ex) when (_loaded)
            {
                // Swallowed, since the base class answers an exception by emptying Data, which turns everything on.
                Keep(
                    $"{path} could not be read, so the switches last read still hold. {ex.GetBaseException().Message}");
            }
        }

        /// <summary>Ends the watch with the host: the base class leaves a file provider it did not create.</summary>
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
                watched?.Dispose();
        }

        private void Keep(string failure)
        {
            IDictionary<string, string?> before = Data;
            if (unreadKey is not null)
            {
                Data = new Dictionary<string, string?>(Data, StringComparer.OrdinalIgnoreCase)
                {
                    [unreadKey] = failure
                };
            }

            // One write can raise several file events, each of which reloads; a load since would have replaced Data.
            if (failure != _failure || !ReferenceEquals(before, _kept))
                Volatile.Write(ref _unreported, failure);
            _failure = failure;
            _kept = Data;
        }
    }

    /// <summary>The framework's JSON parse, whose keys no configuration has seen.</summary>
    private sealed class Parsed() : JsonConfigurationProvider(new JsonConfigurationSource())
    {
        public static IDictionary<string, string?> From(Stream stream)
        {
            using Parsed parsed = new();
            parsed.Load(stream);
            return parsed.Data;
        }
    }
}
