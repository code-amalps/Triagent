using System.Text;

namespace TokenGate.Core.Caching;

/// <summary>
/// Deterministic, dependency-free embedder used by tests, offline threshold tuning and the
/// default development configuration. It is intentionally a lexicon and feature-hashing model,
/// not a learned semantic model: known vocabulary and phrases collapse to concepts, unknown
/// words keep a small weight, and repeated concepts are counted once. It gives repeatable
/// vectors but must not be presented as a substitute for a real embedding provider.
/// </summary>
public sealed class DeterministicEmbedder : IEmbedder
{
    private const double ConceptWeight = 1d;
    private const double UnknownTokenWeight = 0.25d;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "is", "are", "was", "were", "be", "been", "being", "am",
        "do", "does", "did", "doing", "have", "has", "had", "having",
        "i", "me", "my", "mine", "we", "us", "our", "ours", "you", "your", "yours",
        "he", "him", "his", "she", "her", "hers", "it", "its", "they", "them", "their", "theirs",
        "this", "that", "these", "those", "there", "here",
        "what", "which", "who", "whom", "whose", "when", "where", "why", "how",
        "can", "could", "should", "would", "will", "shall", "may", "might", "must",
        "to", "of", "for", "in", "on", "at", "by", "with", "from", "about", "into",
        "over", "under", "again", "further", "then", "once", "and", "or", "but", "if",
        "because", "as", "until", "while", "please", "kindly", "tell", "give", "show",
        "let", "know", "want", "need", "like", "also", "just", "very", "more", "most",
        "some", "any", "each", "every", "s", "t", "im", "ive", "id", "youre", "whats",
        "dont", "doesnt", "didnt", "cant", "couldnt", "shouldnt", "wouldnt", "isnt", "arent",
        "process", "way", "instruction", "instructions", "info", "information", "exactly",
        "currently", "still", "get", "got", "take", "make", "made", "use", "using", "used"
    };

    /// <summary>Lower-cased phrases replaced before tokenization so common intents collapse.</summary>
    private static readonly (string From, string To)[] Phrases =
    [
        ("single sign-on", " sso "),
        ("single sign on", " sso "),
        ("sign up", " create "),
        ("sign-up", " create "),
        ("sign in", " login "),
        ("sign-in", " login "),
        ("sign out", " logout "),
        ("sign-out", " logout "),
        ("log in", " login "),
        ("log-in", " login "),
        ("log out", " logout "),
        ("log-out", " logout "),
        ("money back", " refund "),
        ("card on file", " payment "),
        ("card was declined", " payment error "),
        ("saved card", " payment "),
        ("change my login password", " reset password "),
        ("update my login password", " reset password "),
        ("change my password", " reset password "),
        ("update my password", " reset password "),
        ("change the password", " reset password "),
        ("update the password", " reset password "),
        ("change my account passcode", " reset password "),
        ("change my passcode", " reset password "),
        ("update my passcode", " reset password "),
        ("forgot my password", " reset password "),
        ("forgot my passcode", " reset password "),
        ("password reset", " reset password "),
        ("password recovery", " reset password "),
        ("recover my password", " reset password "),
        ("recover my credentials", " reset password "),
        ("new password", " reset password "),
        ("passcodes", "password"),
        ("passcode", "password"),
        ("two-factor", " mfa "),
        ("multi-factor", " mfa ")
    ];

    private static readonly Dictionary<string, string> Concepts = BuildConcepts();

    public DeterministicEmbedder(int dimensions = 256, string name = "deterministic")
    {
        Dimensions = Math.Max(16, dimensions);
        Name = name;
    }

    public string Name { get; }

    public int Dimensions { get; }

    /// <summary>Embeds text into a normalized feature-hashed vector.</summary>
    public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Embed(text));
    }

    /// <summary>Synchronous embedding primitive shared by the tool and tests.</summary>
    public float[] Embed(string? text)
    {
        var vector = new double[Dimensions];
        var concepts = ExtractWeightedConcepts(text);
        if (concepts.Count == 0)
        {
            return new float[Dimensions];
        }

        foreach (var concept in concepts)
        {
            AddFeature(vector, "w:" + concept.Concept, concept.Weight);
        }

        for (var i = 1; i < concepts.Count; i++)
        {
            var weight = 0.5d * (concepts[i - 1].Weight + concepts[i].Weight);
            AddFeature(
                vector,
                "b:" + concepts[i - 1].Concept + '\u001f' + concepts[i].Concept,
                weight);
        }

        var norm = Math.Sqrt(vector.Sum(value => value * value));
        if (norm <= 0d)
        {
            return new float[Dimensions];
        }

        var result = new float[Dimensions];
        for (var i = 0; i < Dimensions; i++)
        {
            result[i] = (float)(vector[i] / norm);
        }

        return result;
    }

    /// <summary>Cosine similarity for two vectors produced by this embedder.</summary>
    public static double Similarity(IReadOnlyList<float> left, IReadOnlyList<float> right)
    {
        if (left.Count != right.Count || left.Count == 0)
        {
            return 0d;
        }

        double dot = 0d;
        double leftNorm = 0d;
        double rightNorm = 0d;
        for (var i = 0; i < left.Count; i++)
        {
            dot += left[i] * (double)right[i];
            leftNorm += left[i] * (double)left[i];
            rightNorm += right[i] * (double)right[i];
        }

        if (leftNorm <= 0d || rightNorm <= 0d)
        {
            return 0d;
        }

        return Math.Clamp(dot / Math.Sqrt(leftNorm * rightNorm), -1d, 1d);
    }

    /// <summary>Maps raw text to the canonical concept sequence used for feature hashing.</summary>
    public static IReadOnlyList<string> ExtractConcepts(string? text) =>
        ExtractWeightedConcepts(text).Select(item => item.Concept).ToList();

    private static List<(string Concept, double Weight)> ExtractWeightedConcepts(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var concepts = new List<(string Concept, double Weight)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in Tokenize(NormalizePhrases(text)))
        {
            if (StopWords.Contains(token))
            {
                continue;
            }

            var concept = Canonicalize(token);
            if (!seen.Add(concept))
            {
                continue;
            }

            var weight = Concepts.ContainsKey(token) || !string.Equals(concept, token, StringComparison.Ordinal)
                ? ConceptWeight
                : UnknownTokenWeight;
            concepts.Add((concept, weight));
        }

        return concepts;
    }

    private static string NormalizePhrases(string text)
    {
        var value = text.ToLowerInvariant();
        foreach (var phrase in Phrases)
        {
            if (value.Contains(phrase.From, StringComparison.Ordinal))
            {
                value = value.Replace(phrase.From, phrase.To, StringComparison.Ordinal);
            }
        }

        return value;
    }

    private static IEnumerable<string> Tokenize(string text)
    {
        var builder = new StringBuilder();
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                continue;
            }

            if (builder.Length > 0)
            {
                yield return builder.ToString();
                builder.Clear();
            }
        }

        if (builder.Length > 0)
        {
            yield return builder.ToString();
        }
    }

    private static string Canonicalize(string token)
    {
        if (Concepts.TryGetValue(token, out var concept))
        {
            return concept;
        }

        if (token.Length > 3 && token.EndsWith('s') &&
            Concepts.TryGetValue(token[..^1], out var singular))
        {
            return singular;
        }

        return token;
    }

    private void AddFeature(double[] vector, string feature, double weight)
    {
        var hash = Fnv1a(feature);
        var index = (int)(hash % (ulong)Dimensions);
        var sign = ((hash >> 63) & 1) == 0 ? 1d : -1d;
        vector[index] += sign * weight;
    }

    private static ulong Fnv1a(string value)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        var hash = offset;
        foreach (var character in value)
        {
            hash ^= character;
            hash *= prime;
        }

        return hash;
    }

    private static Dictionary<string, string> BuildConcepts()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        AddGroup(map, "reset", "reset", "recovery", "recover", "restore");
        AddGroup(map, "update", "update", "change", "edit", "modify");
        AddGroup(map, "password", "password", "passwords", "passphrase", "credential", "credentials");
        AddGroup(map, "email", "email", "mail");
        AddGroup(map, "account", "account", "profile");
        AddGroup(map, "login", "login", "logon", "signin", "authenticate", "authentication", "sso");
        AddGroup(map, "logout", "logout", "signout");
        AddGroup(map, "mfa", "mfa");
        AddGroup(map, "cancel", "cancel", "cancelled", "canceled", "terminate", "stop");
        AddGroup(map, "order", "order", "purchase", "booking");
        AddGroup(map, "refund", "refund", "reimburse", "reimbursement", "reimbursed");
        AddGroup(map, "return", "return", "sendback", "exchange");
        AddGroup(map, "price", "price", "pricing", "cost", "charge", "fee", "rate");
        AddGroup(map, "hours", "hour", "hours", "time", "availability", "available", "open", "opening", "schedule");
        AddGroup(map, "close", "close", "closing", "closed", "shut");
        AddGroup(map, "support", "support", "help", "assistance", "service", "customer");
        AddGroup(map, "shipping", "shipping", "delivery", "deliver", "ship", "courier");
        AddGroup(map, "payment", "payment", "pay", "paid", "billing", "invoice", "statement", "card", "creditcard", "debit");
        AddGroup(map, "plan", "plan", "subscription", "tier", "package");
        AddGroup(map, "premium", "premium");
        AddGroup(map, "basic", "basic");
        AddGroup(map, "pro", "pro");
        AddGroup(map, "enterprise", "enterprise");
        AddGroup(map, "standard", "standard");
        AddGroup(map, "upgrade", "upgrade", "upsell");
        AddGroup(map, "downgrade", "downgrade");
        AddGroup(map, "delete", "delete", "remove", "erase", "destroy");
        AddGroup(map, "create", "create", "add", "new", "register", "signup", "invite");
        AddGroup(map, "address", "address", "location", "directions");
        AddGroup(map, "phone", "phone", "telephone", "mobile", "call");
        AddGroup(map, "store", "store", "shop", "branch");
        AddGroup(map, "policy", "policy", "rule", "terms", "guideline");
        AddGroup(map, "warranty", "warranty", "guarantee");
        AddGroup(map, "trial", "trial", "free", "demo");
        AddGroup(map, "security", "security", "secure", "safe", "privacy");
        AddGroup(map, "error", "error", "issue", "problem", "bug", "failure", "fail", "declined");
        AddGroup(map, "status", "status", "state", "progress");
        AddGroup(map, "document", "document", "doc", "file", "paperwork");
        AddGroup(map, "manager", "manager", "supervisor", "admin", "administrator");
        AddGroup(map, "employee", "employee", "staff", "agent", "representative", "rep");
        AddGroup(map, "today", "today", "now", "current");
        AddGroup(map, "tomorrow", "tomorrow");
        AddGroup(map, "yesterday", "yesterday");
        AddGroup(map, "week", "week", "weekly");
        AddGroup(map, "month", "month", "monthly");
        AddGroup(map, "year", "year", "yearly", "annual");
        AddGroup(map, "january", "january");
        AddGroup(map, "february", "february");
        AddGroup(map, "march", "march");
        AddGroup(map, "april", "april");
        AddGroup(map, "may-month", "may");
        AddGroup(map, "june", "june");
        AddGroup(map, "july", "july");
        AddGroup(map, "august", "august");
        AddGroup(map, "september", "september");
        AddGroup(map, "october", "october");
        AddGroup(map, "november", "november");
        AddGroup(map, "december", "december");
        AddGroup(map, "book", "book", "reserve", "reservation");
        AddGroup(map, "find", "find", "locate", "search", "lookup");
        AddGroup(map, "send", "send", "forward");
        AddGroup(map, "download", "download", "export");
        AddGroup(map, "upload", "upload", "import");
        AddGroup(map, "install", "install", "setup", "configure");
        AddGroup(map, "enable", "enable", "activate", "turnon");
        AddGroup(map, "disable", "disable", "deactivate", "turnoff");
        AddGroup(map, "limit", "limit", "quota", "cap");
        AddGroup(map, "usage", "usage", "consumption");
        AddGroup(map, "token", "token", "tokens");
        AddGroup(map, "key", "key", "apikey");
        AddGroup(map, "model", "model", "deployment");
        AddGroup(map, "request", "request", "query");
        AddGroup(map, "response", "response", "answer", "reply");
        AddGroup(map, "latency", "latency", "delay", "speed");
        AddGroup(map, "saving", "saving", "savings", "discount", "sale", "sales");
        AddGroup(map, "cache", "cache", "caching");
        AddGroup(map, "semantic", "semantic", "similarity", "embedding");
        AddGroup(map, "budget", "budget", "spend");
        AddGroup(map, "alert", "alert", "notification", "warning");
        AddGroup(map, "dashboard", "dashboard", "console", "ui");
        AddGroup(map, "route", "route", "routing", "fallback");
        AddGroup(map, "test", "test", "testing", "sample");
        AddGroup(map, "documentation", "documentation", "docs", "guide");
        AddGroup(map, "example", "example");
        AddGroup(map, "question", "question", "ask", "inquiry");
        AddGroup(map, "ticket", "ticket", "case", "incident");
        AddGroup(map, "priority", "priority", "urgent", "severity");
        AddGroup(map, "due", "due", "deadline");
        AddGroup(map, "start", "start", "begin", "launch");
        AddGroup(map, "end", "end", "finish", "complete");
        AddGroup(map, "pause", "pause", "hold", "suspend");
        AddGroup(map, "resume", "resume", "continue", "restart");
        AddGroup(map, "verify", "verify", "validate", "confirm");
        AddGroup(map, "approve", "approve", "accept", "authorize");
        AddGroup(map, "reject", "reject", "deny", "decline");
        AddGroup(map, "connect", "connect", "integration", "link", "merge");
        AddGroup(map, "disconnect", "disconnect", "unlink");
        AddGroup(map, "sync", "sync", "synchronize");
        AddGroup(map, "webhook", "webhook", "callback");
        AddGroup(map, "url", "url", "endpoint");
        AddGroup(map, "region", "region", "zone");
        AddGroup(map, "timezone", "timezone", "tz");
        AddGroup(map, "language", "language", "locale");
        AddGroup(map, "currency", "currency", "usd", "dollar", "eur");
        AddGroup(map, "tax", "tax", "vat");
        AddGroup(map, "total", "total", "sum", "amount");
        AddGroup(map, "balance", "balance", "remaining");
        AddGroup(map, "credit", "credit", "credits");
        AddGroup(map, "expire", "expire", "expiration", "expiry");
        AddGroup(map, "renew", "renew", "renewal");

        return map;
    }

    private static void AddGroup(Dictionary<string, string> map, string concept, params string[] variants)
    {
        foreach (var variant in variants)
        {
            map.TryAdd(variant, concept);
        }
    }
}
