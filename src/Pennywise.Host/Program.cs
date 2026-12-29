var app = WebApplication.CreateBuilder(args).Build();

app.MapGet("/health", () => Results.Text("ok"));

app.Run();

public partial class Program;
