using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using RecipeFinder.Services;
namespace RecipeFinder.Api;

public sealed class Passwords : IPasswords
{
    private readonly PasswordHasher<object> hasher = new(Options.Create(new PasswordHasherOptions { IterationCount = 210000 }));
    private readonly object marker = new();
    private readonly string dummy;
    public Passwords() { dummy = hasher.HashPassword(marker, Convert.ToHexString(RandomNumberGenerator.GetBytes(32))); }
    public string Hash(string password) => hasher.HashPassword(marker, password);
    public bool Verify(string hash, string password)
    {
        try { return hasher.VerifyHashedPassword(marker, hash == Convert.ToBase64String(new byte[61]) ? dummy : hash, password) != PasswordVerificationResult.Failed; }
        catch (FormatException) { return false; }
    }
}
public sealed class ServerTickets : IServerTickets
{
    private readonly JsonWebTokenHandler handler = new();
    private readonly SymmetricSecurityKey key;
    public ServerTickets(IConfiguration config)
    {
        var secret = config["Auth:SigningKey"] ?? throw new InvalidOperationException("Run infra/setup.ps1 to generate Auth signing key.");
        // Render generates 32 random bytes encoded as Base64. Existing local keys are hex strings.
        if (secret.Length < 64 &&
            (!Convert.TryFromBase64String(secret, new byte[32], out var written) || written != 32))
            throw new InvalidOperationException("Auth signing key is too short.");
        key = new(Encoding.UTF8.GetBytes(secret));
    }
    public string Issue(string userId, string sessionId) => handler.CreateToken(new SecurityTokenDescriptor {
        Issuer="RecipeFinder", Audience="RecipeFinder.InternalSession", Expires=DateTime.UtcNow.AddMinutes(15),
        SigningCredentials=new(key,SecurityAlgorithms.HmacSha256),
        Claims=new Dictionary<string,object> { ["sub"]=userId,["sid"]=sessionId,["jti"]=Guid.CreateVersion7().ToString() }
    });
    public async Task<bool> ValidAsync(string jwt,string userId,string sessionId)
    {
        var result=await handler.ValidateTokenAsync(jwt,new TokenValidationParameters { ValidateIssuer=true,ValidIssuer="RecipeFinder",ValidateAudience=true,
            ValidAudience="RecipeFinder.InternalSession",ValidateLifetime=true,ClockSkew=TimeSpan.Zero,ValidateIssuerSigningKey=true,
            IssuerSigningKey=key,ValidAlgorithms=[SecurityAlgorithms.HmacSha256],RequireSignedTokens=true,RequireExpirationTime=true });
        return result.IsValid && result.ClaimsIdentity.FindFirst("sub")?.Value==userId && result.ClaimsIdentity.FindFirst("sid")?.Value==sessionId;
    }
}
public sealed class SessionAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    IIdentityStore store, IServerTickets tickets) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header=Request.Headers.Authorization.ToString();
        if(string.IsNullOrEmpty(header))return AuthenticateResult.NoResult();
        if(!header.StartsWith("Bearer ",StringComparison.OrdinalIgnoreCase)||header.Length!=71)return AuthenticateResult.Fail("Invalid session");
        var session=await store.AccessSessionAsync(AuthService.HashToken(header[7..]),Context.RequestAborted);
        if(session is null||!await tickets.ValidAsync(session.ServerJwt,session.UserId,session.Id))return AuthenticateResult.Fail("Session expired");
        var principal=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,session.UserId),new Claim("sid",session.Id)],Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal,Scheme.Name));
    }
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {Response.StatusCode=401;Response.Headers.WWWAuthenticate="Bearer";await Response.WriteAsJsonAsync(new {title="Войдите в аккаунт.",status=401});}
}
