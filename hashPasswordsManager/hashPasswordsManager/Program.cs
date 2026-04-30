using Core.Interfaces;
using hashPasswordsManager.Services;
using hashPasswordsManager.Storages;
using hashPasswordsManager.Tasks;
using MongoDB.Driver;

internal class Program
{
    private static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Information);

        builder.Services.AddCors(options =>
        {
            options.AddPolicy("AllowAll", policy =>
            {
                policy.AllowAnyOrigin()
                      .AllowAnyMethod()
                      .AllowAnyHeader();
            });
        });

        builder.Services.AddControllers()
            .AddXmlSerializerFormatters()
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.PropertyNamingPolicy = null;
            });

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddHttpClient();

        var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb")
                                    ?? "mongodb://mongo:27017/?replicaSet=rs0";

        builder.Services.AddSingleton<IMongoClient>(sp =>
        {
            var settings = MongoClientSettings.FromConnectionString(mongoConnectionString);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
            settings.ConnectTimeout = TimeSpan.FromSeconds(10);
            return new MongoClient(settings);
        });

        builder.Services.AddSingleton<IHashedPasswordStorage, MongoHashedPasswordStorage>();

        builder.Services.AddSingleton<RequestStatusService>();

        builder.Services.AddSingleton<IRabbitMqManagerService, RabbitMqManagerService>();
        builder.Services.AddHostedService(sp => (RabbitMqManagerService)sp.GetRequiredService<IRabbitMqManagerService>());

        builder.Services.AddScoped<TaskCreationService>();

        var app = builder.Build();

        app.UseCors("AllowAll");
        app.UseAuthorization();
        app.MapControllers();

        using (var scope = app.Services.CreateScope())
        {
            var taskService = scope.ServiceProvider.GetRequiredService<TaskCreationService>();
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();

            try
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await taskService.ResumeIncompleteTasksAsync();
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Ошибка при восстановлении незавершённых задач");
                    }
                });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Не удалось инициализировать восстановление задач");
            }
        }

        var statusService = app.Services.GetRequiredService<RequestStatusService>();
        var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (s, e) => cts.Cancel();

        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), cts.Token);
                    statusService.CleanupOldRequests();
                }
            }
            catch (OperationCanceledException) { }
        });

        app.Run();
    }
}