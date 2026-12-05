using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Generators;
using Turbo.Database.Context;
using Turbo.Database.Entities.Security;
using Turbo.Primitives.Players;

namespace Turbo.Web.Accounts;

/// <summary>
/// Signing in to the public site with a hotel name and a password, as a CMS does. Hashes are
/// bcrypt as PHP writes them (<c>$2y$</c>, cost 12, what AtomCMS uses), so passwords copied from
/// a Morningstar hotel work unchanged. A stored unsalted MD5, from older CMSes, is accepted once
/// and replaced with bcrypt, as AtomCMS does.
/// </summary>
public sealed class WebPasswords(
    IDbContextFactory<TurboDbContext> dbCtxFactory,
    ILogger<WebPasswords> logger
)
{
    /// <summary>The shortest password accepted, AtomCMS's.</summary>
    public const int MIN_LENGTH = 6;

    /// <summary>bcrypt reads no further than 72 bytes, so a longer password would be cut silently.</summary>
    public const int MAX_BYTES = 72;

    private const string VERSION = "2y";
    private const int COST = 12;
    private const int SALT_BYTES = 16;
    private const int MD5_HEX_LENGTH = 32;

    // Checked against when there is no such player, so a wrong name takes as long as a wrong password.
    private static readonly Lazy<string> NoOne = new(() => Hash(Guid.NewGuid().ToString("N")));

    /// <summary>Why the password can't be used; null when it can.</summary>
    public static string? Check(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MIN_LENGTH)
            return $"Your password needs at least {MIN_LENGTH} characters.";

        if (Encoding.UTF8.GetByteCount(password) > MAX_BYTES)
            return $"Your password can be at most {MAX_BYTES} characters.";

        return null;
    }

    /// <summary>The player with that name and password; null when either is wrong.</summary>
    public async Task<PlayerId?> SignInAsync(string? name, string? password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(password))
            return null;

        var key = PlayerNames.Key(name);

        var db = await dbCtxFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var dbScope = db.ConfigureAwait(false);

        var row = await db
            .PlayerPasswords.Where(x => x.PlayerEntity.NameKey == key)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (row is null)
        {
            Matches(NoOne.Value, password);

            return null;
        }

        var match = Matches(row.PasswordHash, password);

        if (match == Match.Unreadable)
            logger.LogWarning(
                "Player {PlayerId}'s stored password is neither bcrypt nor MD5, so it can't be signed in with; set a new one",
                row.PlayerEntityId
            );

        if (match is Match.No or Match.Unreadable)
            return null;

        if (match == Match.Outdated)
        {
            row.PasswordHash = Hash(password);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            logger.LogInformation(
                "Player {PlayerId}'s password moved from MD5 to bcrypt on signing in",
                row.PlayerEntityId
            );
        }

        return row.PlayerEntityId;
    }

    /// <summary>Gives the player this password, replacing any they had.</summary>
    public async Task SetAsync(PlayerId player, string password, CancellationToken ct)
    {
        var db = await dbCtxFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var dbScope = db.ConfigureAwait(false);

        var row = await db
            .PlayerPasswords.FirstOrDefaultAsync(x => x.PlayerEntityId == player.Value, ct)
            .ConfigureAwait(false);

        if (row is null)
            db.PlayerPasswords.Add(
                new PlayerPasswordEntity
                {
                    PlayerEntityId = player.Value,
                    PasswordHash = Hash(password),
                    PlayerEntity = null!,
                }
            );
        else
            row.PasswordHash = Hash(password);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>A new bcrypt hash of the password, in PHP's <c>$2y$</c> form.</summary>
    internal static string Hash(string password) =>
        OpenBsdBCrypt.Generate(
            VERSION,
            password.ToCharArray(),
            RandomNumberGenerator.GetBytes(SALT_BYTES),
            COST
        );

    internal enum Match
    {
        No,
        Yes,

        /// <summary>Right, but stored in a way that should be replaced.</summary>
        Outdated,

        /// <summary>The stored hash is no kind this reads, so nothing matches it.</summary>
        Unreadable,
    }

    internal static Match Matches(string stored, string password)
    {
        if (stored.StartsWith('$'))
        {
            try
            {
                return OpenBsdBCrypt.CheckPassword(stored, password.ToCharArray())
                    ? Match.Yes
                    : Match.No;
            }
            catch (ArgumentException)
            {
                return Match.Unreadable;
            }
        }

        if (stored.Length != MD5_HEX_LENGTH || !stored.All(char.IsAsciiHexDigit))
            return Match.Unreadable;

        var given = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(password)));

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(given),
            Encoding.ASCII.GetBytes(stored.ToLowerInvariant())
        )
            ? Match.Outdated
            : Match.No;
    }
}
