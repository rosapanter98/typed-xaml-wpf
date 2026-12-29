using System.Threading.Channels;

namespace TypedXaml.Wpf.Tool;

internal static partial class Program
{
    // Save notifications often arrive as several writes, or a replace/rename.
    // Collapse a burst by physical path and run a single candidate build at a time.
    private sealed class ExpressionChanges : IDisposable
    {
        private readonly List<FileSystemWatcher> watchers = [];
        private readonly Channel<string> paths = Channel.CreateBounded<string>(4096);
        private readonly string root;

        public ExpressionChanges(string root)
        {
            this.root = root;
            Observe(root, linked: null);
        }

        public bool Pending => paths.Reader.TryPeek(out _);

        public void IncludeLinkedInputs(IEnumerable<string> inputs)
        {
            foreach (var group in inputs.Where(path => !Inside(root, path))
                .GroupBy(path => Path.GetDirectoryName(path)!, StringComparer.OrdinalIgnoreCase))
                Observe(group.Key, group.ToHashSet(StringComparer.OrdinalIgnoreCase));
        }

        private void Observe(string directory, HashSet<string>? linked)
        {
            var watcher = new FileSystemWatcher(directory) { IncludeSubdirectories = linked is null };
            watchers.Add(watcher);
            foreach (var pattern in new[] { "*.xaml", "*.csproj", "*.cs", "*.props", "*.targets" }) watcher.Filters.Add(pattern);
            watcher.Changed += (_, args) => Changed(args.FullPath);
            watcher.Created += (_, args) => Changed(args.FullPath);
            watcher.Deleted += (_, args) => Changed(args.FullPath);
            watcher.Renamed += (_, args) =>
            {
                Changed(args.OldFullPath);
                Changed(args.FullPath);
            };
            watcher.Error += (_, _) => Fail();
            watcher.EnableRaisingEvents = true;

            void Changed(string path)
            {
                if (linked is not null && !linked.Contains(path) ||
                    path.EndsWith("_wpftmp.csproj", StringComparison.OrdinalIgnoreCase)) return;
                Publish(path);
            }
        }

        private void Fail() => paths.Writer.TryComplete(new InvalidOperationException(
            "Rebuild required. The source watcher lost changes. Start a fresh session."));

        private void Publish(string path)
        {
            if (!paths.Writer.TryWrite(path)) Fail();
        }

        public void Retry(IEnumerable<string> touched)
        {
            foreach (var path in touched) Publish(path);
        }

        public async Task<HashSet<string>> NextAsync(CancellationToken token)
        {
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await paths.Reader.WaitToReadAsync(token);
            do
            {
                while (paths.Reader.TryRead(out var path)) changed.Add(path);
                await Task.Delay(200, token);
            } while (Pending);
            if (paths.Reader.Completion.IsFaulted) await paths.Reader.Completion;
            return changed;
        }

        public void Dispose()
        {
            foreach (var watcher in watchers) watcher.Dispose();
        }
    }
}
