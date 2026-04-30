using Worker.Services;

internal class Program
{
    private static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        builder.Services.AddControllers();
        builder.Services.AddEndpointsApiExplorer();

        builder.Services.AddSingleton<IRabbitMqWorkerService, RabbitMqWorkerService>();
        builder.Services.AddHostedService(sp => (RabbitMqWorkerService)sp.GetRequiredService<IRabbitMqWorkerService>());

        builder.Services.AddSingleton<WorkerTaskQueue>();
        builder.Services.AddHostedService<TaskProcessorService>();

        builder.Services.AddScoped<HashService>();

        var app = builder.Build();

        app.MapControllers();
        app.Run();
    }
}