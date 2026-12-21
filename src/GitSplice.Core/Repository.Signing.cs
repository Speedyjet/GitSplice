namespace GitSplice.Core;

public enum SignatureStatus
{
    /// <summary>The commit is not signed.</summary>
    None,
    /// <summary>Valid signature from a trusted key.</summary>
    Good,
    /// <summary>Valid signature, but git cannot tell whether the key is trusted (not in allowed signers / trust db).</summary>
    GoodUntrusted,
    /// <summary>Signature does not match the commit — it was changed after signing.</summary>
    Bad,
    ExpiredSignature,
    ExpiredKey,
    RevokedKey,
    /// <summary>Signed, but the signature cannot be checked here (key or tool missing).</summary>
    CannotCheck,
}

public sealed record CommitSignature(SignatureStatus Status, string Signer, string Key)
{
    public bool IsSigned => Status != SignatureStatus.None;

    public string Description => Status switch
    {
        SignatureStatus.None => "not signed",
        SignatureStatus.Good => "verified",
        SignatureStatus.GoodUntrusted => "valid signature, key not marked as trusted",
        SignatureStatus.Bad => "BAD signature — the commit was changed after it was signed",
        SignatureStatus.ExpiredSignature => "signature has expired",
        SignatureStatus.ExpiredKey => "signed with an expired key",
        SignatureStatus.RevokedKey => "signed with a revoked key",
        _ => "signed, but cannot be verified on this computer",
    };

    /// <summary>Maps git's %G? letter (see `git help log`, "PRETTY FORMATS").</summary>
    public static SignatureStatus StatusFromLetter(string letter) => letter.Trim() switch
    {
        "G" => SignatureStatus.Good,
        "U" => SignatureStatus.GoodUntrusted,
        "B" => SignatureStatus.Bad,
        "X" => SignatureStatus.ExpiredSignature,
        "Y" => SignatureStatus.ExpiredKey,
        "R" => SignatureStatus.RevokedKey,
        "E" => SignatureStatus.CannotCheck,
        _ => SignatureStatus.None,
    };
}

public enum SigningFormat { OpenPgp, Ssh, X509 }

public sealed record SigningSettings(bool SignCommits, SigningFormat Format, string? Key, bool SetForThisRepositoryOnly)
{
    public static string ConfigValue(SigningFormat format) => format switch
    {
        SigningFormat.Ssh => "ssh",
        SigningFormat.X509 => "x509",
        _ => "openpgp",
    };

    public static SigningFormat FormatFromConfig(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "ssh" => SigningFormat.Ssh,
        "x509" => SigningFormat.X509,
        _ => SigningFormat.OpenPgp,
    };
}

public sealed partial class Repository
{
    /// <summary>Checks the signature of one commit. Verification can be slow, so this is per commit, not per graph row.</summary>
    public async Task<CommitSignature> GetSignatureAsync(string sha)
    {
        var result = await TryQueryAsync("show", "-s", "--format=%G?%x1f%GS%x1f%GK", sha).ConfigureAwait(false);
        if (!result.Success) return new CommitSignature(SignatureStatus.None, "", "");
        var fields = result.StdOut.TrimEnd('\n', '\r').Split('\x1f');
        var status = CommitSignature.StatusFromLetter(fields[0]);
        return new CommitSignature(status, fields.Length > 1 ? fields[1] : "", fields.Length > 2 ? fields[2] : "");
    }

    /// <summary>Effective signing settings, and whether this repository overrides the global ones.</summary>
    public async Task<SigningSettings> GetSigningSettingsAsync()
    {
        var signCommits = await GetConfigAsync("commit.gpgsign").ConfigureAwait(false);
        var format = await GetConfigAsync("gpg.format").ConfigureAwait(false);
        var key = await GetConfigAsync("user.signingkey").ConfigureAwait(false);
        var localSign = await TryQueryAsync("config", "--local", "--get", "commit.gpgsign").ConfigureAwait(false);
        var localKey = await TryQueryAsync("config", "--local", "--get", "user.signingkey").ConfigureAwait(false);
        return new SigningSettings(
            string.Equals(signCommits?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            SigningSettings.FormatFromConfig(format),
            string.IsNullOrWhiteSpace(key) ? null : key.Trim(),
            localSign.Success || localKey.Success);
    }

    /// <summary>
    /// Writes commit.gpgsign, gpg.format and user.signingkey globally or for this repository.
    /// Every commit GitSplice makes goes through git, so signing then applies to commits,
    /// amends, rebases and rewords alike.
    /// </summary>
    public async Task SetSigningSettingsAsync(SigningSettings settings)
    {
        var scope = settings.SetForThisRepositoryOnly ? "--local" : "--global";
        await RunAsync("config", scope, "commit.gpgsign", settings.SignCommits ? "true" : "false").ConfigureAwait(false);
        await RunAsync("config", scope, "gpg.format", SigningSettings.ConfigValue(settings.Format)).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(settings.Key))
            await TryRunAsync("config", scope, "--unset", "user.signingkey").ConfigureAwait(false);
        else
            await RunAsync("config", scope, "user.signingkey", settings.Key.Trim()).ConfigureAwait(false);

        if (!settings.SetForThisRepositoryOnly)
        {
            // Repository-level values would silently win over the new global ones.
            foreach (var key in new[] { "commit.gpgsign", "gpg.format", "user.signingkey" })
                await TryRunAsync("config", "--local", "--unset", key).ConfigureAwait(false);
        }
    }
}
