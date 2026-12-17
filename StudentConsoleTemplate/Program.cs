// See https://aka.ms/new-console-template for more information
using RoboWarehouse;

Game.Connect();
try
{
    int[] wanted = Warehouse.GetOrderCodes();
    for (int i = 0; i < Warehouse.ShelfCount; i++)
    {
        if (wanted.Length > 0)
        {
            int code = Robot.Scan();
            bool needed = false;
            for (int j = 0; j < wanted.Length; j++)
            {
                if (wanted[j] == code)
                {
                    needed = true;
                    break;
                }
            }
            if (needed)
                Robot.Collect();
        }
        if (i < Warehouse.ShelfCount - 1)
            Robot.Move();
    }
    Console.WriteLine(Game.Won ? "Задание выполнено!" : "Заказ ещё не завершён.");
}
finally
{
    Game.Disconnect();
}
