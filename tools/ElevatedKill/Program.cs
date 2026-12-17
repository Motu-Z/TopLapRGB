using System.Diagnostics;
class Program {
  static int Main(string[] args) {
    foreach (var a in args) {
      try { Process.GetProcessById(int.Parse(a)).Kill(true); Console.WriteLine($"killed {a}"); }
      catch (Exception ex) { Console.WriteLine($"fail {a}: {ex.Message}"); }
    }
    return 0;
  }
}
