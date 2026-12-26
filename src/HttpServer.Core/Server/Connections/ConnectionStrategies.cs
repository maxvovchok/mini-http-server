using HttpServer.Core.Domain;

namespace HttpServer.Core.Server.Connections;

/// <summary>
/// Шаблон Strategy: спосіб виконання обробки одного TCP-з'єднання. Хост не знає, потік це чи задача пулу,
/// і вибирає стратегію за налаштуванням Mode під час запуску; нову модель обробки (напр. обмежений пул)
/// можна додати новим класом без зміни хоста.
/// </summary>
public interface IConnectionStrategy
{
    string Name { get; }
    /// <summary>Запустити обробку з'єднання; метод не чекає її завершення.</summary>
    void Run(Func<Task> connectionWork);
}

/// <summary>Багатопотоковий режим: окремий фоновий потік ОС на кожне з'єднання (блокуючий ввід-вивід).</summary>
public sealed class ThreadPerConnectionStrategy : IConnectionStrategy
{
    public string Name => "потік на з'єднання";

    public void Run(Func<Task> connectionWork)
    {
        var thread = new Thread(() => connectionWork().GetAwaiter().GetResult())
            { IsBackground = true, Name = "http-connection" };
        thread.Start();
    }
}

/// <summary>Подієвий режим: асинхронна задача; потік пулу зайнятий лише під час обробки, а не очікування мережі.</summary>
public sealed class AsyncTaskStrategy : IConnectionStrategy
{
    public string Name => "асинхронний (подієвий)";
    public void Run(Func<Task> connectionWork) => _ = Task.Run(connectionWork);
}

public static class ConnectionStrategies
{
    public static IConnectionStrategy For(ProcessingMode mode) => mode switch
    {
        ProcessingMode.ThreadPerConnection => new ThreadPerConnectionStrategy(),
        _ => new AsyncTaskStrategy(),
    };
}
