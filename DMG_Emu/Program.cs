internal class Program
{
  static void Main(string[] args)
  {
    string romPath = args.FirstOrDefault(a => !a.StartsWith("--"))
        ?? "game/Pokemon - Blue Version (USA, Europe) (SGB Enhanced).gb";

    ICartridge? currentCartridge = null;
    string currentRom = romPath;

    AppDomain.CurrentDomain.ProcessExit += (sender, e) =>
    {
      if (currentCartridge != null)
        SaveManager.SaveData(currentRom, currentCartridge);
    };

    while (true)
    {
      if (!File.Exists(romPath))
      {
        Console.WriteLine($"ROM file not found: {romPath}");
        return;
      }

      byte[] rom = File.ReadAllBytes(romPath);
      ICartridge cartridge = CartridgeFactory.LoadCartridge(rom);
      SaveManager.LoadSaveData(romPath, cartridge);

      currentCartridge = cartridge;
      currentRom = romPath;

      MMU mmu = new MMU(cartridge);
      DMG dmg = new DMG(mmu, romPath);

      dmg.Run();
      SaveManager.SaveData(romPath, cartridge);

      if (dmg.NextRom == null) break;
      romPath = dmg.NextRom;
    }
  }
}
