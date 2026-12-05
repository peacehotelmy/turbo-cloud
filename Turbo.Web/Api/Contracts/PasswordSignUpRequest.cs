namespace Turbo.Web.Api.Contracts;

/// <summary>A new account without Discord: its hotel name, password, and <c>male</c> or <c>female</c>.</summary>
public sealed record PasswordSignUpRequest(string? Name, string? Password, string? Gender);
