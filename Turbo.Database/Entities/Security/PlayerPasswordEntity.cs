using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Turbo.Database.Entities.Players;

namespace Turbo.Database.Entities.Security;

/// <summary>
/// The password a player signs in to the public site with, beside or instead of Discord: one a
/// player. A bcrypt hash as PHP writes it (<c>$2y$</c>), so a CMS's hashes copy across; an old
/// CMS's unsalted MD5 is taken once and replaced by bcrypt at the next sign-in.
/// </summary>
[Table("player_passwords")]
[Index(nameof(PlayerEntityId), IsUnique = true)]
public class PlayerPasswordEntity : TurboEntity
{
    public const int HASH_MAX_LENGTH = 255;

    [Column("player_id")]
    public required int PlayerEntityId { get; set; }

    [Column("password_hash")]
    [StringLength(HASH_MAX_LENGTH)]
    public required string PasswordHash { get; set; }

    [ForeignKey(nameof(PlayerEntityId))]
    public required PlayerEntity PlayerEntity { get; set; }
}
