using Pennywise.Data;

var builder = WebApplication.CreateBuilder(args);
var folder = builder.Configuration["Data:Folder"];
if (string.IsNullOrWhiteSpace(folder))
    folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "pennywise");
var database = new Database(folder);
builder.Services.AddSingleton(database);
var app = builder.Build();

foreach (var migration in Migrator.Run(database))
    app.Logger.LogInformation("Ran migration {Migration} on {Database}", migration, database.Path);

app.MapGet("/health", () => Results.Text("ok"));

app.Run();

public partial class Program;
