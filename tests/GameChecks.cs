using System;
using System.Drawing;
using TwinDesk;

// Pure geometry and synthetic paths. No foreground inspection or real input.
internal static class GameChecks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public static void Main()
    {
        var monitor = new Rectangle(0, 0, 1920, 1080);
        var side = new Rectangle(-2560, -280, 2560, 1440);
        Check(GameGuard.CoversMonitor(monitor, monitor), "borderless fullscreen");
        Check(GameGuard.CoversMonitor(side, side), "secondary monitor");
        Check(GameGuard.CoversMonitor(new Rectangle(-8, -8, 1936, 1096), monitor), "overscan");
        Check(!GameGuard.CoversMonitor(new Rectangle(-8, -8, 1936, 1056), monitor), "visible taskbar");
        Check(!GameGuard.CoversMonitor(new Rectangle(40, 0, 1880, 1080), monitor), "left taskbar");
        Check(!GameGuard.CoversMonitor(new Rectangle(-2560, -280, 2560, 1392), side), "secondary taskbar");
        Check(!GameGuard.CoversMonitor(monitor, side), "different monitors");
        Check(!GameGuard.CoversMonitor(monitor, Rectangle.Empty), "empty monitor");
        Console.WriteLine("PASS fullscreen geometry and taskbars");

        foreach (string path in new[] {
            @"D:\SteamLibrary\SteamApps\common\Sample\client.exe",
            @"C:/Epic Games/Sample/client.exe", @"D:\XboxGames\Sample\Content\App.exe",
            @"D:\Games\Sample\Sample.exe", @"D:\腾讯游戏\测试程序\test.exe",
            @"C:\Other\Example-Win64-Shipping.EXE", @"C:\Other\Example-Win32-Shipping.exe" })
            Check(GameGuard.GamePath(path), "game path missed");
        foreach (string path in new[] {
            null, "", @"C:\Windows\explorer.exe", @"D:\MyGamesArchive\app.exe",
            @"C:\Program Files (x86)\Steam\steam.exe", @"D:\Epic Games\Launcher\bin\client.exe",
            @"D:\Epic Games\UE\UnrealEditor.exe", @"C:\tools\Test-Win64-Shipping.exe.bak",
            @"D:\SteamApps\common-tools\utility.exe", @"C:\Office\games.exe" })
            Check(!GameGuard.GamePath(path), "false positive in ordinary path");
        Console.WriteLine("PASS game install paths, launchers and ordinary executables");
    }
}
