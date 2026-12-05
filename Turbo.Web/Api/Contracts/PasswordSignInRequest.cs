namespace Turbo.Web.Api.Contracts;

/// <summary>A hotel name and its password, to sign in to the site with.</summary>
public sealed record PasswordSignInRequest(string? Name, string? Password);
