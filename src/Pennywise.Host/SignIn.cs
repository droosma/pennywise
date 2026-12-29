using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Validators;
using Pennywise.Data;

namespace Pennywise.Host;

public static partial class SignIn
{
    internal const string MicrosoftScheme = "Microsoft";

    private const string Authority = "https://login.microsoftonline.com/common/v2.0";
    private const string SignInPath = "/aanmelden";
    private const string SignOutPath = "/afmelden";
    private const string NoAccessPath = "/geen-toegang";
    private const string RefusalLogged = "refusal-logged";
    private const string FakeUserId = "aad:00000000-0000-0000-0000-000000000000:00000000-0000-0000-0000-000000000001";

#if DEBUG
    private const bool DebugBuild = true;
#else
    private const bool DebugBuild = false;
#endif

    public static void AddSignIn(this WebApplicationBuilder builder)
    {
        var fake = builder.Configuration.GetValue<bool>("Auth:FakeLogin:Enabled");
        CheckFakeLogin(fake, DebugBuild, builder.Environment.IsDevelopment());
        var clientId = builder.Configuration["Auth:Microsoft:ClientId"];
        var clientSecret = builder.Configuration["Auth:Microsoft:ClientSecret"];
        var microsoft = !string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret);

        builder.Services.AddSingleton(new Options(microsoft, fake));
        builder.Services.AddSingleton<Users>();
        builder.Services.AddSingleton<AccessRequests>();
        builder.Services.AddDataProtection()
            .SetApplicationName("pennywise")
            .PersistKeysToFileSystem(new DirectoryInfo(
                DataFolder.Ensure(DataFolder.Resolve(builder.Configuration["Data:Folder"]), "keys")));
        builder.Services.AddAntiforgery();

        var authentication = builder.Services
            .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(cookie =>
            {
                cookie.Cookie.Name = "pennywise";
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                cookie.Cookie.SameSite = SameSiteMode.Lax;
                cookie.ExpireTimeSpan = TimeSpan.FromDays(90);
                cookie.SlidingExpiration = true;
                cookie.LoginPath = SignInPath;
                cookie.AccessDeniedPath = NoAccessPath;
                cookie.ReturnUrlParameter = "returnUrl";
            });

        if (microsoft)
            AddMicrosoft(authentication, clientId!, clientSecret!);

        builder.Services.AddScoped<IAuthorizationHandler, OnTheListHandler>();
        builder.Services.AddAuthorization(authorization =>
        {
            var onTheList = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new OnTheList())
                .Build();
            authorization.DefaultPolicy = onTheList;
            authorization.FallbackPolicy = onTheList;
        });
    }

    public static void MapSignIn(this WebApplication app)
    {
        FillEmptyList(app);

        app.MapGet(SignInPath, (HttpContext context, IAntiforgery antiforgery, Options options) =>
            SignInPage(context, antiforgery, options)).AllowAnonymous();

        app.MapPost(SignInPath, StartSignIn).AllowAnonymous();

        app.MapPost(SignOutPath, async (HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
                return Results.Redirect($"{SignInPath}?fout=verlopen");

            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect(SignInPath);
        }).AllowAnonymous();

        app.MapGet(NoAccessPath, async (HttpContext context, IAntiforgery antiforgery, Users users) =>
        {
            if (CurrentUser.From(context.User) is not { } user)
                return Results.Redirect(SignInPath);

            if (users.Find(user.Id) is not null)
                return Results.Redirect(LocalUrl(context.Request.Query["returnUrl"]));

            await LogRefusalOnce(context, user);

            var encoder = HtmlEncoder.Default;
            return Page("Geen toegang", $"""
                <p>{encoder.Encode(user.Name)}, dit account staat niet op de lijst van deze Pennywise.</p>
                <p>Vraag iemand die al toegang heeft om je toe te voegen, op de pagina Toegang. Sta je daar niet bij? Meld je dan af en weer aan.</p>
                <p>Dit is het nummer van je account:</p>
                <p><code>{encoder.Encode(user.Id)}</code></p>
                {Form(context, antiforgery, SignOutPath, "Afmelden")}
                """);
        }).AllowAnonymous();
    }

    internal static void CheckFakeLogin(bool enabled, bool debugBuild, bool development)
    {
        if (enabled && !(debugBuild && development))
            throw new InvalidOperationException(
                "Auth:FakeLogin:Enabled works only in a Debug build in the Development environment. " +
                "Remove the setting. Pennywise does not start.");
    }

    internal static string LocalUrl(string? url) =>
        url is ['/', ..] && url is not ['/', '/' or '\\', ..] && url.All(character => character is >= ' ' and <= '~') ? url : "/";

    private static void AddMicrosoft(AuthenticationBuilder authentication, string clientId, string clientSecret)
    {
        authentication.AddOpenIdConnect(MicrosoftScheme, oidc =>
        {
            oidc.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            oidc.Authority = Authority;
            oidc.ClientId = clientId;
            oidc.ClientSecret = clientSecret;
            oidc.ResponseType = OpenIdConnectResponseType.Code;
            oidc.Scope.Clear();
            oidc.Scope.Add("openid");
            oidc.Scope.Add("profile");
            oidc.MapInboundClaims = false;
            oidc.GetClaimsFromUserInfoEndpoint = false;
            oidc.SaveTokens = false;
            oidc.DisableTelemetry = true;

            oidc.Events.OnTokenValidated = context =>
            {
                var token = context.Principal!;
                if (CurrentUser.IdFrom(token.FindFirst("tid")?.Value, token.FindFirst("oid")?.Value) is { } id)
                    context.Principal = new CurrentUser(id, token.FindFirst("name")?.Value ?? "").ToPrincipal(MicrosoftScheme);
                else
                    context.Fail("The token of Microsoft has no tenant ID and object ID.");

                return Task.CompletedTask;
            };

            oidc.Events.OnRemoteFailure = context =>
            {
                LogFailure(context.HttpContext, context.Failure);
                var returnUrl = LocalUrl(context.Properties?.RedirectUri);
                context.Response.Redirect($"{SignInPath}?fout=geweigerd&returnUrl={Uri.EscapeDataString(returnUrl)}");
                context.HandleResponse();
                return Task.CompletedTask;
            };
        });

        authentication.Services.AddOptions<OpenIdConnectOptions>(MicrosoftScheme).PostConfigure(oidc =>
            oidc.TokenValidationParameters.IssuerValidator =
                AadIssuerValidator.GetAadIssuerValidator(Authority, oidc.Backchannel).Validate);
    }

    private static async Task LogRefusalOnce(HttpContext context, CurrentUser user)
    {
        var session = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (!session.Succeeded || !session.Properties.Items.TryAdd(RefusalLogged, ""))
            return;

        Logger(context).LogWarning("Refused account {Id}: it is not on the list", user.Id);
        context.RequestServices.GetRequiredService<AccessRequests>().Refused(user);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, session.Principal, session.Properties);
    }

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SignIn));

    private static void LogFailure(HttpContext context, Exception? failure) =>
        Logger(context)
            .LogWarning(
                "Sign-in with Microsoft failed: {Failure} {Code}",
                failure?.GetType().Name,
                MicrosoftErrorCode().Match(failure?.ToString() ?? "").Value);

    private static async Task<IResult> StartSignIn(HttpContext context, IAntiforgery antiforgery, Options options)
    {
        if (!await antiforgery.IsRequestValidAsync(context))
            return Results.Redirect($"{SignInPath}?fout=verlopen");

        var form = await context.Request.ReadFormAsync();
        var returnUrl = LocalUrl(form["returnUrl"]);
        if (options.Fake && form.ContainsKey("nep"))
        {
            await context.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                new CurrentUser(FakeUserId, "Sam Voorbeeld").ToPrincipal("Fake"),
                new AuthenticationProperties { IsPersistent = true });
            return Results.Redirect(returnUrl);
        }

        if (!options.Microsoft)
            return Results.Redirect(SignInPath);

        try
        {
            var properties = new AuthenticationProperties { IsPersistent = true, RedirectUri = returnUrl };
            await context.ChallengeAsync(MicrosoftScheme, properties);
            return Results.Empty;
        }
        catch (InvalidOperationException exception)
        {
            LogFailure(context, exception);
            return Results.Redirect($"{SignInPath}?fout=onbereikbaar&returnUrl={Uri.EscapeDataString(returnUrl)}");
        }
    }

    private static IResult SignInPage(HttpContext context, IAntiforgery antiforgery, Options options)
    {
        var returnUrl = LocalUrl(context.Request.Query["returnUrl"]);
        var message = context.Request.Query["fout"].ToString() switch
        {
            "geweigerd" => "Het aanmelden bij Microsoft is niet gelukt. Probeer het opnieuw.",
            "onbereikbaar" => "Microsoft is nu niet bereikbaar. Controleer de internetverbinding en probeer het opnieuw.",
            "verlopen" => "De pagina was verlopen. Probeer het opnieuw.",
            _ => null,
        };

        var body = message is null ? "" : $"<p role=\"alert\"><strong>{message}</strong></p>";
        body += options.Microsoft
            ? Form(context, antiforgery, SignInPath, "Aanmelden met Microsoft", returnUrl)
            : "<p>Aanmelden met Microsoft is niet ingesteld. De beheerder moet dat eerst doen.</p>";
        if (options.Fake)
            body += Form(context, antiforgery, SignInPath, "Nep-aanmelding (alleen voor ontwikkeling)", returnUrl, "nep");

        return Page("Aanmelden", body);
    }

    private static string Form(
        HttpContext context, IAntiforgery antiforgery, string action, string button, string? returnUrl = null, string? name = null)
    {
        var encoder = HtmlEncoder.Default;
        var token = antiforgery.GetAndStoreTokens(context);
        var hidden = $"<input type=\"hidden\" name=\"{encoder.Encode(token.FormFieldName)}\" value=\"{encoder.Encode(token.RequestToken!)}\">";
        if (returnUrl is not null)
            hidden += $"<input type=\"hidden\" name=\"returnUrl\" value=\"{encoder.Encode(returnUrl)}\">";
        var named = name is null ? "" : $" name=\"{name}\"";

        return $"<form method=\"post\" action=\"{action}\">{hidden}<p><button{named}>{button}</button></p></form>";
    }

    private static IResult Page(string title, string body) => Results.Content(
        $"""
        <!DOCTYPE html>
        <html lang="nl">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="color-scheme" content="light dark">
        <title>{title} - Pennywise</title>
        <link rel="icon" href="/icon.svg" type="image/svg+xml">
        <link rel="stylesheet" href="/app.css">
        </head>
        <body>
        <main>
        <h1>{title}</h1>
        {body}
        </main>
        </body>
        </html>
        """,
        "text/html; charset=utf-8");

    private static void FillEmptyList(WebApplication app)
    {
        var configured = AllowedUsers(app.Configuration);
        var users = app.Services.GetRequiredService<Users>();
        var listed = users.All().Select(user => user.Id).ToHashSet();

        if (listed.Count == 0)
        {
            var now = app.Services.GetRequiredService<TimeProvider>().GetUtcNow();
            foreach (var id in configured)
                users.Add(id, "", now);
        }
        else if (configured.Any(id => !listed.Contains(id)))
        {
            app.Logger.LogWarning(
                "Auth:AllowedUsers has an account that is not added: the setting only fills an empty list of users.");
        }
    }

    private static List<string> AllowedUsers(IConfiguration configuration)
    {
        var section = configuration.GetSection("Auth:AllowedUsers");
        var values = string.IsNullOrWhiteSpace(section.Value)
            ? section.GetChildren().Select(child => child.Value ?? "")
            : [section.Value];

        return values
            .Select(value => CurrentUser.Normalize(value) ?? throw new InvalidOperationException(
                $"Auth:AllowedUsers has '{value}', which is not of the form aad:<tenant id>:<object id>. " +
                "Pennywise does not start."))
            .Distinct()
            .ToList();
    }

    [GeneratedRegex(@"AADSTS\d+")]
    private static partial Regex MicrosoftErrorCode();

    private sealed record Options(bool Microsoft, bool Fake);

    private sealed class OnTheList : IAuthorizationRequirement;

    private sealed class OnTheListHandler(Users users) : AuthorizationHandler<OnTheList>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, OnTheList requirement)
        {
            if (CurrentUser.From(context.User) is { } current && users.Find(current.Id) is { } listed)
            {
                if (listed.Name.Length == 0 && current.Name.Length > 0)
                    users.Rename(current.Id, current.Name);

                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }
}
