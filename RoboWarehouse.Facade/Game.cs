using CodeLab.Client;
namespace RoboWarehouse;

public static class Game
{
    private static BridgeClient? client;
    internal static BridgeClient Client => client ?? throw new InvalidOperationException("Сначала вызовите Game.Connect().");
    public static bool IsConnected => client?.IsConnected == true;
    public static void Connect(int port = 5050)
    {
        if (IsConnected) return;
        client?.Dispose();
        client = new BridgeClient();
        try { client.Connect(port: port); } catch { client.Dispose(); client = null; throw; }
    }
    public static void Disconnect() { var previous = client; client = null; previous?.Disconnect(); }
    public static void Wait(double seconds) => Client.Call("game.wait", new { seconds, realtime = false });
    public static void WaitReal(double seconds) => Client.Call("game.wait", new { seconds, realtime = true });
    public static void Print(string message) => Client.SendCommand("game.print", message);
    public static void Reset(int level = 1) => Client.Call("game.reset", new { level });
    public static void Stop() => Client.Call("game.stop");
    public static bool Won => Client.Get<bool>("game.won");
}
public static class Robot
{
    public static void Move(int steps = 1) => Game.Client.SendCommand("robot.move", steps);
    public static void TurnLeft() => Game.Client.SendCommand("robot.turnLeft");
    public static void TurnRight() => Game.Client.SendCommand("robot.turnRight");
    public static int Scan() => Game.Client.SendCommand("robot.scan").GetInt32();
    public static void Collect() => Game.Client.SendCommand("robot.collect");
    public static int Energy => Game.Client.Get<int>("robot.energy");
}
public static class Warehouse
{
    public static int ShelfCount => Game.Client.Get<int>("warehouse.shelfCount");
    public static int[] GetOrderCodes() => Game.Client.Get<int[]>("warehouse.orderCodes");
}
