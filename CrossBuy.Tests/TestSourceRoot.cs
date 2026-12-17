using System;
using System.IO;

namespace CrossBuy.Tests
{
    // Where source-reading pins find the repository. A test built out of tree (an overlay build whose bin sits in a
    // scratch folder) cannot reach the repo by walking up from its own folder, so the lookup tries, in order:
    //   1. CROSSBUY_REPO_ROOT, the same variable AccessDeniedGuardTests honours;
    //   2. up from the test assembly's folder (an in-tree bin);
    //   3. up from the current directory (dotnet test run from inside the repo).
    // The repo is the folder holding CrossBuy/CrossBuy.csproj.
    internal static class TestSourceRoot
    {
        public static string Find()
        {
            var env = Environment.GetEnvironmentVariable("CROSSBUY_REPO_ROOT");
            if (!string.IsNullOrWhiteSpace(env) && IsRoot(env)) return Path.GetFullPath(env);
            foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var d = new DirectoryInfo(start);
                while (d != null && !IsRoot(d.FullName)) d = d.Parent;
                if (d != null) return d.FullName;
            }
            throw new InvalidOperationException(
                "repo root not found: set CROSSBUY_REPO_ROOT, or run from inside the repository");
        }

        static bool IsRoot(string dir) => File.Exists(Path.Combine(dir, "CrossBuy", "CrossBuy.csproj"));
    }
}
