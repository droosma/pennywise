using Pennywise.Data;
using Pennywise.Host;

var builder = WebApplication.CreateBuilder(args);
var folder = DataFolder.Resolve(builder.Configuration["Data:Folder"]);
var database = new Database(folder);
builder.Services.AddSingleton(database);
builder.AddSignIn();
var app = builder.Build();
app.Logger.WarnWhenOpenToOthers(folder);

foreach (var migration in Migrator.Run(database))
    app.Logger.LogInformation("Ran migration {Migration} on {Database}", migration, database.Path);

app.MapSignIn();
app.MapGet("/health", () => Results.Text("ok")).AllowAnonymous();

app.Run();

public partial class Program;
