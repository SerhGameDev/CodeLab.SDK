# CodeLab.SDK

C# SDK (.NET 8) для внешнего управления учебными Unity-играми. Репозиторий содержит независимый протокол, TCP клиент и пример игрового фасада RoboWarehouse.

Сборка: `dotnet build CodeLab.SDK.sln`. Тесты: `dotnet test CodeLab.SDK.sln`.
Пример: `dotnet run --project StudentConsoleTemplate` при запущенной игре (127.0.0.1:5050).

Для своей консоли добавьте ProjectReference на RoboWarehouse.Facade.csproj либо установите три локальных NuGet пакета из поставки: CodeLab.Protocol, CodeLab.Client, RoboWarehouse.Facade версии 0.1.0. Фасад транзитивно подключает ядро.

```csharp
using RoboWarehouse;
Game.Connect();
for (int i = 0; i < 6; i++) Robot.Move();
Console.WriteLine(Game.Won);
Game.Disconnect();
```

Синхронный API предназначен только для внешнего консольного потока. Нельзя блокировать им основной поток Unity/WPF. Асинхронный API: BridgeClient.ConnectAsync, SendCommandAsync, GetAsync<T>, SetAsync, SubscribeAsync. Dispose/Disconnect закрывают соединение. После timeout/cancel создайте новый клиент. Game.Connect создаёт его автоматически.

По умолчанию запрос ждёт до 30 секунд. BridgeClient.Timeout настраивается. Game.Wait учитывает игровое время; Game.WaitReal — реальное. Debug/Trace включаются CODELAB_LOG_LEVEL. Диагностика идёт в stderr, обычный Console.WriteLine остаётся stdout.

Код ученической программы выполняется внешним процессом и имеет права текущей учётной записи; runner не является песочницей. Для класса используйте обычные ограниченные учётные записи.

Игра, Unity-пакет, исходные модели, спецификация и полный отчёт поставляются отдельно в CodeLabFramework. Публикация этого репозитория не означает публикацию пакетов на nuget.org.
