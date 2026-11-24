using System.Security.Cryptography;

namespace WardType.Core.Security;

/// <summary>
/// Configuration parameters for cryptographic random password generation.
/// </summary>
public sealed record PasswordGeneratorOptions(
    int Length = 20,
    bool Uppercase = true,
    bool Lowercase = true,
    bool Digits = true,
    bool Symbols = true,
    bool AvoidAmbiguous = true);

/// <summary>
/// Configuration parameters for cryptographic Diceware-style passphrase generation.
/// </summary>
public sealed record PassphraseOptions(
    int WordCount = 5,
    string Separator = "-",
    bool Capitalize = true,
    bool IncludeNumber = true);

/// <summary>
/// Cryptographically secure password and passphrase generator backed by <see cref="RandomNumberGenerator"/>.
/// Guarantees inclusion of every enabled character class followed by an unbiased Fisher-Yates shuffle.
/// </summary>
public static class PasswordGenerator
{
    private const string UpperAll = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    private const string UpperSafe = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string LowerAll = "abcdefghijklmnopqrstuvwxyz";
    private const string LowerSafe = "abcdefghijkmnopqrstuvwxyz";
    private const string DigitsAll = "0123456789";
    private const string DigitsSafe = "23456789";
    private const string SymbolsSet = "!@#$%^&*-_=+?~";

    // Curated clean, distinct, easy-to-type English vocabulary for high-entropy passphrases.
    private static readonly string[] PassphraseWords =
    {
        "amber", "anchor", "apple", "apron", "arbor", "archer", "arctic", "arena", "arrow", "aspen",
        "atlas", "autumn", "badge", "bakery", "bamboo", "banjo", "banner", "barley", "barrel", "basil",
        "beacon", "beaver", "berry", "bicycle", "birch", "bison", "blade", "blazer", "bloom", "blossom",
        "bonus", "border", "bottle", "boulder", "breeze", "bridge", "bright", "bronze", "brook", "bubble",
        "bucket", "buffer", "bugle", "cabin", "cactus", "camel", "camera", "campus", "canary", "candle",
        "canyon", "carbon", "cargo", "carpet", "castle", "cedar", "celery", "chalk", "charm", "cherry",
        "chime", "cipher", "circle", "citrus", "clasp", "clover", "cobalt", "coffee", "comet", "compass",
        "copper", "coral", "corner", "cotton", "cougar", "cradle", "crane", "creek", "crest", "cricket",
        "crimson", "crown", "crystal", "current", "cypress", "dagger", "daisy", "dancer", "dawn", "delta",
        "desert", "diamond", "dolphin", "domain", "dragon", "drawer", "drift", "drum", "eagle", "echo",
        "eclipse", "eddy", "ember", "emerald", "engine", "epoch", "falcon", "feather", "fender", "fern",
        "festival", "fiber", "field", "filter", "finch", "firefly", "fjord", "flame", "flint", "flora",
        "flute", "focus", "forest", "forge", "fossil", "fountain", "fox", "frost", "galaxy", "garden",
        "garlic", "garnet", "gazelle", "geyser", "ginger", "glacier", "glade", "glass", "glider", "globe",
        "golden", "gorge", "granite", "grape", "gravel", "gravity", "green", "grid", "griffin", "grove",
        "guitar", "harbor", "harvest", "haven", "hawk", "hazel", "hearth", "heather", "helmet", "heron",
        "hidden", "highland", "horizon", "hornet", "hound", "hummingbird", "icicle", "iguana", "indigo", "inkwell",
        "iris", "iron", "island", "ivory", "jacket", "jade", "jaguar", "jasmine", "javelin", "jester",
        "journal", "juniper", "kayak", "keeper", "kettle", "keyhole", "kestrel", "keystone", "kimono", "kindred",
        "kingfisher", "kitten", "knight", "koala", "lagoon", "lantern", "larch", "lark", "laser", "laurel",
        "lava", "lemon", "leopard", "liberty", "lichen", "lighthouse", "lilac", "linden", "linen", "lion",
        "lizard", "locket", "lotus", "lumber", "lunar", "lynx", "magnet", "magpie", "mahogany", "mallet",
        "mammoth", "mango", "mantel", "maple", "marble", "margin", "marigold", "marina", "marmot", "meadow",
        "melon", "mercury", "mesa", "meteor", "mineral", "mint", "mirror", "misty", "monarch", "monsoon",
        "moonbeam", "morning", "mosaic", "moss", "muffin", "mulberry", "mustang", "myrtle", "nebula", "nectar",
        "needle", "nickel", "nimbus", "noble", "north", "nutmeg", "oasis", "obelisk", "ocean", "ochre",
        "olive", "omega", "onyx", "opal", "orange", "orbit", "orchid", "oriole", "osprey", "otter",
        "outpost", "owl", "oxygen", "paddle", "pagoda", "palace", "panda", "panther", "paper", "paprika",
        "parcel", "parchment", "parrot", "pastel", "path", "patio", "pebble", "pelican", "pencil", "penguin",
        "peony", "pepper", "perch", "petal", "phantom", "phoenix", "piano", "picnic", "pigeon", "pillar",
        "pilot", "pine", "pioneer", "pippin", "pixel", "planet", "plaza", "plover", "plum", "plume",
        "pocket", "polar", "pollen", "pomelo", "pond", "poplar", "poppy", "portal", "prairie", "prism",
        "puffin", "pulse", "pumpkin", "pyramid", "python", "quail", "quartz", "quiver", "rabbit", "radar",
        "radish", "raindrop", "ramble", "raptor", "raven", "redwood", "reef", "relic", "ribbon", "ridge",
        "ripple", "river", "robin", "rocket", "rooster", "rose", "ruby", "rudder", "runner", "sable",
        "saddle", "safari", "saffron", "sage", "sailor", "salmon", "sandstone", "sapphire", "saturn", "scarlet",
        "sceptre", "schooner", "scooter", "scroll", "sculptor", "seagull", "seal", "sequoia", "shadow", "shell",
        "shelter", "sherbet", "shield", "shimmer", "shingle", "shipyard", "signal", "silver", "skylark", "slate",
        "sleigh", "snowfall", "solar", "solstice", "sonnet", "sorrel", "sparrow", "spectrum", "sphere", "spruce",
        "squirrel", "starlight", "statue", "steam", "steel", "steeple", "stone", "stork", "storm", "stream",
        "studio", "sugar", "summer", "summit", "sunbeam", "sundial", "sunset", "swallow", "sycamore", "symbol",
        "tablet", "tamarind", "tangerine", "tapestry", "target", "teapot", "temple", "terra", "thimble", "thistle",
        "thrush", "thunder", "thyme", "ticket", "tiger", "timber", "tinsel", "topaz", "torch", "torrent",
        "toucan", "tower", "trail", "treasure", "treble", "trident", "trillium", "trophy", "tropic", "trout",
        "trumpet", "tulip", "tundra", "tunnel", "turban", "turbine", "turnip", "turtle", "twilight", "umbra",
        "unicorn", "uplift", "uranium", "valley", "velvet", "venture", "veranda", "verbena", "vertex", "vessel",
        "vibrant", "victor", "village", "vineyard", "violet", "violin", "vortex", "voyager", "walnut", "walrus",
        "wander", "labyrinth", "warden", "waterfall", "wave", "weather", "whisper", "widget", "wildcat", "willow",
        "windmill", "winter", "wisteria", "wizard", "wolf", "wombat", "woodland", "wren", "yarrow", "yellow",
        "yonder", "zenith", "zephyr", "zinnia", "zodiac"
    };

    public static string Generate(PasswordGeneratorOptions? options = null)
    {
        options ??= new PasswordGeneratorOptions();
        int length = Math.Clamp(options.Length, 8, 64);

        var pools = new List<string>(4);
        if (options.Uppercase) pools.Add(options.AvoidAmbiguous ? UpperSafe : UpperAll);
        if (options.Lowercase) pools.Add(options.AvoidAmbiguous ? LowerSafe : LowerAll);
        if (options.Digits) pools.Add(options.AvoidAmbiguous ? DigitsSafe : DigitsAll);
        if (options.Symbols) pools.Add(SymbolsSet);

        if (pools.Count == 0)
            pools.Add(LowerSafe + DigitsSafe);

        string combined = string.Concat(pools);
        var chars = new char[length];
        int pos = 0;

        // Guarantee at least one character from each enabled character class.
        foreach (var pool in pools)
        {
            if (pos >= length) break;
            chars[pos++] = pool[RandomNumberGenerator.GetInt32(pool.Length)];
        }

        while (pos < length)
        {
            chars[pos++] = combined[RandomNumberGenerator.GetInt32(combined.Length)];
        }

        // Fisher-Yates cryptographic shuffle.
        for (int i = chars.Length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    public static string GeneratePassphrase(PassphraseOptions? options = null)
    {
        options ??= new PassphraseOptions();
        int count = Math.Clamp(options.WordCount, 3, 12);
        string sep = options.Separator ?? "-";
        var words = new string[count];

        for (int i = 0; i < count; i++)
        {
            string w = PassphraseWords[RandomNumberGenerator.GetInt32(PassphraseWords.Length)];
            if (options.Capitalize && w.Length > 0)
                w = char.ToUpperInvariant(w[0]) + w.Substring(1);
            words[i] = w;
        }

        if (options.IncludeNumber)
        {
            int idx = RandomNumberGenerator.GetInt32(count);
            words[idx] += RandomNumberGenerator.GetInt32(10, 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return string.Join(sep, words);
    }
}
