namespace CatchTableReservation;

static class Program
{
    /// <summary>
    ///  프로그램 진입점
    /// </summary>
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
