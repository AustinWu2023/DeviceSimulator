using ItriCncSimulator.Models.ITRI;

namespace ItriCncSimulator.Models;

public class ItriCnc
{
    public bool IsConnected { get; set; } // 控制器是否連線中
    public Controller Controller { get; set; } = default!;
}