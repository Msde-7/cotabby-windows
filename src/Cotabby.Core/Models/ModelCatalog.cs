namespace Cotabby.Core.Models;

/// <summary>
/// A model the app can run. Built-in models carry a download URL. A model the
/// user dropped into the models folder has none.
/// </summary>
public sealed record CotabbyModel
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }

    /// <summary>Short human description shown in pickers ("fastest", "recommended").</summary>
    public string Subtitle { get; init; } = "";

    /// <summary>Hugging Face URL of the .gguf file, or empty for a model the user supplied.</summary>
    public required string DownloadUrl { get; init; }

    public bool IsCustom => DownloadUrl.Length == 0;

    /// <summary>Size of the served file, shown before a download starts.</summary>
    public required long ApproxSizeBytes { get; init; }

    /// <summary>Lowercase SHA-256 hex digest of the served GGUF file (required for curated downloads).</summary>
    public string? Sha256 { get; init; }

    /// <summary>Context window to allocate at load time (token count).</summary>
    public required int ContextLength { get; init; }

    /// <summary>The file name under the models directory. Built-in models take it from their URL.</summary>
    public string FileName
    {
        get => _fileName ?? Path.GetFileName(new Uri(DownloadUrl).AbsolutePath);
        init => _fileName = value;
    }

    private readonly string? _fileName;
}

/// <summary>
/// Built-in model list. It is code and not configuration because the list is short and the
/// prompting strategy depends on the model.
/// </summary>
public static class ModelCatalog
{
    /// <summary>
    /// Builds a Hugging Face direct-download URL pinned to one commit of the source repository so
    /// a later re-upload cannot change the bytes (ported from FuJacob/cotabby #917).
    /// </summary>
    private static string HfUrl(string repo, string revision, string file) =>
        $"https://huggingface.co/{repo}/resolve/{revision}/{file}?download=true";

    public static IReadOnlyList<CotabbyModel> All { get; } =
    [
        // The base checkpoints upstream Cotabby ships plus compact dense bases for Windows.
        // Each entry pins its Hugging Face commit, exact Content-Length, and LFS SHA-256.
        new CotabbyModel
        {
            Id = "tabby-2-mini",
            DisplayName = "Cotabby Mini",
            Subtitle = "A solid everyday balance · 1.3 GB",
            DownloadUrl = HfUrl("mradermacher/Qwen3.5-2B-Base-i1-GGUF", "209c5e51cc8ceee9b70facbcf36c57d7968ba543", "Qwen3.5-2B-Base.i1-Q4_K_M.gguf"),
            ApproxSizeBytes = 1_274_397_056,
            Sha256 = "e3daa3f6e5ed8de264fc6e4128713ae1eb0c2649ad69b83f97bfc6a6ddca3da8",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "tabby-2-nano",
            DisplayName = "Cotabby Nano",
            Subtitle = "Fastest, for older or low-memory PCs · 0.6 GB",
            DownloadUrl = HfUrl("mradermacher/Qwen3.5-0.8B-Base-i1-GGUF", "0adcee13f1a32c38fdbdb93e21d57e76b5640836", "Qwen3.5-0.8B-Base.i1-Q6_K.gguf"),
            ApproxSizeBytes = 629_744_512,
            Sha256 = "febd85051361ccb34d0925744c819f9ae0724117e8f946a2852dd0edfa90a5a1",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "granite-4.0-350m",
            DisplayName = "Granite 4.0 350M",
            Subtitle = "Ultra-light IBM dense base, fast prefix reuse · 279 MB",
            DownloadUrl = HfUrl("ibm-granite/granite-4.0-350m-base-GGUF", "b2628819fb4e3ee4a42988e532483124b3366bd2", "granite-4.0-350m-base-Q6_K.gguf"),
            ApproxSizeBytes = 292_803_456,
            Sha256 = "74617537843234b70c0aebb81d866fe454c1550c044e8938ed6d3f6c4ecc8cbe",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "qwen-2.5-0.5b",
            DisplayName = "Qwen 2.5 0.5B",
            Subtitle = "Compact dense base, fast prefix reuse · 379 MB",
            DownloadUrl = HfUrl("mradermacher/Qwen2.5-0.5B-GGUF", "87d752690ccba5de5aa9eb4045cc0e930899b0ef", "Qwen2.5-0.5B.Q4_K_M.gguf"),
            ApproxSizeBytes = 397_807_968,
            Sha256 = "8d20785a927eb0f0a2a56cf5a959dc65b44a52d1eb6b65d5061de5f87d0e15ef",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "smollm2-360m",
            DisplayName = "SmolLM2 360M",
            Subtitle = "Very small dense base, fast on CPU/iGPU · 350 MB",
            DownloadUrl = HfUrl("mradermacher/SmolLM2-360M-GGUF", "630c4866d716e28f45a516ed00e2882149726c13", "SmolLM2-360M.Q6_K.gguf"),
            ApproxSizeBytes = 367_358_464,
            Sha256 = "52632a5528e056fff8b139cf7ff2a5d1a2730e269b4e23a88178a17c4413020e",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "smollm2-135m",
            DisplayName = "SmolLM2 135M",
            Subtitle = "Tiniest dense base, instant on low-end PCs · 138 MB",
            DownloadUrl = HfUrl("mradermacher/SmolLM2-135M-GGUF", "bf92313aa80eb55329ae75ccce3743101784c802", "SmolLM2-135M.Q8_0.gguf"),
            ApproxSizeBytes = 144_810_944,
            Sha256 = "b0ff351a3d3b9f3f9989014cd9c543e0002f509bfe5b5e90f20be1ee7a82d812",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "tabby-2-base",
            DisplayName = "Cotabby Base",
            Subtitle = "Higher-quality suggestions · 3.9 GB",
            DownloadUrl = HfUrl("mradermacher/gemma-4-E2B-i1-GGUF", "a9bf638e53783fc93778f357cc5c672eab5393b1", "gemma-4-E2B.i1-Q6_K.gguf"),
            ApproxSizeBytes = 3_845_328_608,
            Sha256 = "20f49b221691c71d955e1d5a840b6e26329db4a5e1626f702fa4226e80a9c629",
            ContextLength = 4096,
        },
        new CotabbyModel
        {
            Id = "tabby-2-pro",
            DisplayName = "Cotabby Pro",
            Subtitle = "Best quality, needs 16 GB of memory · 5.3 GB",
            DownloadUrl = HfUrl("mradermacher/gemma-4-E4B-i1-GGUF", "8d1efb45cd65f46a70ac918584e2f0244117465f", "gemma-4-E4B.i1-Q4_K_M.gguf"),
            ApproxSizeBytes = 5_335_274_240,
            Sha256 = "687f4cce47eac6ccfc595fd9517215fb964e5e5be17d4774b25b8add401d6d3c",
            ContextLength = 4096,
        },
    ];

    private const string CustomIdPrefix = "custom:";

    /// <summary>The built-in models plus every other GGUF file in the models folder.</summary>
    public static IReadOnlyList<CotabbyModel> Available()
    {
        var directory = DefaultLocalDirectory();
        if (!Directory.Exists(directory)) return All;

        var builtIn = All.Select(m => m.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var custom = Directory.EnumerateFiles(directory, "*.gguf")
            .Where(path => !builtIn.Contains(Path.GetFileName(path)))
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Select(Custom);
        return [.. All, .. custom];
    }

    public static CotabbyModel? FindById(string id) =>
        id.StartsWith(CustomIdPrefix, StringComparison.Ordinal)
            ? Available().FirstOrDefault(m => m.Id == id)
            : All.FirstOrDefault(m => m.Id == id);

    private static CotabbyModel Custom(string path)
    {
        long bytes = new FileInfo(path).Length;
        return new CotabbyModel
        {
            Id = CustomIdPrefix + Path.GetFileName(path),
            DisplayName = Path.GetFileNameWithoutExtension(path),
            Subtitle = $"Your own model · {bytes / 1e9:0.0} GB",
            DownloadUrl = "",
            FileName = Path.GetFileName(path),
            ApproxSizeBytes = bytes,
            ContextLength = 4096,
        };
    }

    /// <summary>Environment variable that points the model cache at another folder.</summary>
    public const string DirectoryOverrideVariable = "COTABBY_MODELS_DIR";

    /// <summary>Where GGUF files are cached. Defaults to %LOCALAPPDATA%\Cotabby\models.</summary>
    public static string DefaultLocalDirectory() =>
        Environment.GetEnvironmentVariable(DirectoryOverrideVariable) is { Length: > 0 } custom
            ? custom
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cotabby", "models");
}
