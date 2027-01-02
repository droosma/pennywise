using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pennywise.Data;
using Pennywise.Host;
using Pennywise.Host.Pages.Budget;

var builder = WebApplication.CreateBuilder(args);
var development = builder.Environment.IsDevelopment();
var folderSetting = builder.Configuration["Data:Folder"];
var excelFolder = builder.Configuration["Excel:Folder"];
TemporaryFolders.Keep(folderSetting, excelFolder);
if (development)
    TemporaryFolders.RemoveLeftOversOnce();
var temporaryFolder = development && string.IsNullOrWhiteSpace(folderSetting);
var folder = DataFolder.Resolve(folderSetting, development);
var database = new Database(folder);
Migrator.RefuseReleaseDatabase(database, development);
builder.Services.AddSingleton(database);
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton(Copies.Beside(database));
builder.Services.AddSingleton<DailyCopy>();
builder.Services.AddHostedService(services => services.GetRequiredService<DailyCopy>());
builder.Services.AddSingleton<BudgetStore>();
builder.Services.AddSingleton<MeterStore>();
builder.Services.AddSingleton<ScenarioStore>();
builder.Services.AddSingleton(services => ActivatorUtilities.CreateInstance<ExcelFollower>(
    services, string.IsNullOrWhiteSpace(excelFolder) ? folder : excelFolder));
builder.Services.AddHostedService(services => services.GetRequiredService<ExcelFollower>());
builder.Services.AddSingleton<SavedNotices>();
builder.Services.AddSingleton<SavedAnswers>();
builder.Services.AddSingleton<SavedBatches>();
builder.Services.AddSingleton<TickDrafts>();
builder.Services.AddSingleton<PlacedAnswers>();
builder.Services.AddSingleton<AnswerUndo>();
builder.Services.AddSingleton<ProposalVisits>();
builder.AddSignIn(folder);
builder.Services.AddSingleton<TransactionStore>();
builder.Services.AddSingleton<SettlementStore>();
builder.Services.AddSingleton<LoanStore>();
builder.Services.AddSingleton<LoanReader>();
builder.Services.AddSingleton<LoanUndos>();
builder.Services.AddSingleton<DepositReader>();
builder.Services.AddSingleton<TogetherProposals>();
builder.Services.AddSingleton<TogetherVisits>();
builder.Services.AddSingleton<EventUndos>();
builder.Services.AddSingleton<RuleStore>();
builder.Services.AddSingleton<BalanceStore>();
builder.Services.AddSingleton<AccountBalances>();
builder.Services.AddSingleton<Importer>();
builder.Services.AddSingleton<OpenQuestions>();
builder.Services.AddSingleton<Ticking>();
builder.Services.AddSingleton<ReserveReader>();
builder.Services.AddSingleton<LinePayments>();
builder.Services.AddSingleton<AccountUndos>();
builder.Services.AddSingleton<PotUndos>();
builder.Services.AddSingleton<MeterUndos>();
builder.Services.AddSingleton<OwnAccountGuesses>();
builder.Services.AddSingleton<BankNames>();
var modelProblem = builder.AddModel();
builder.Services.AddSingleton<ProposalStore>();
builder.Services.AddSingleton<OpenProposals>();
builder.Services.AddSingleton<ProposalWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<ProposalWorker>());
builder.Services.AddRazorPages();
var app = builder.Build();
if (temporaryFolder)
{
    app.Logger.LogInformation("Development without Data:Folder: the data is in the new temporary folder {Folder}", folder);
    app.Lifetime.ApplicationStopped.Register(() =>
    {
        SqliteConnection.ClearAllPools();
        TemporaryFolders.Remove(folder);
    });
}

if (development && app.Configuration.GetValue<bool>("Testing:StopWhenInputCloses"))
    app.StopWhenInputCloses();
app.Logger.WarnWhenOpenToOthers(folder);
if (modelProblem is not null)
    app.Logger.LogError("Pennywise works without a model: {Problem}", modelProblem);

foreach (var migration in Migrator.Run(database, development, app.Services.GetRequiredService<TimeProvider>()))
    app.Logger.LogInformation("Ran migration {Migration} on {Database}", migration, database.Path);

if (!development)
    app.UseExceptionHandler("/Error");

app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.ContentSecurityPolicy =
        "default-src 'self'; frame-ancestors 'none'; form-action 'self' https://login.microsoftonline.com";
    headers.XContentTypeOptions = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    return next(context);
});
app.UseStaticFiles();
app.Use((context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    });
    return next(context);
});
app.UseAuthentication();
app.UseAuthorization();
app.Use((context, next) =>
{
    if (context.Request.ContentLength > StartModel.MaxRequestBytes && context.Request.Path.StartsWithSegments(StartModel.Path))
    {
        context.Response.Redirect($"{StartModel.Path}?fout=groot");
        return Task.CompletedTask;
    }

    return next(context);
});

app.MapSignIn();
app.MapRazorPages();
app.MapGet("/health", () => Results.Text("ok")).AllowAnonymous();
app.MapGet("/instellingen", () => Results.Redirect("/budget"));
app.MapGet("/transacties/vragen/lijst", (HttpRequest request) =>
    Results.Redirect($"/transacties?toon=te-doen{request.QueryString.Value?.Replace('?', '&')}"));

app.Run();

public partial class Program;
