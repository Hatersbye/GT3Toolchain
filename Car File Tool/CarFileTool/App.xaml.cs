namespace CarFileTool;
public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 0 || !e.Args[0].StartsWith("--"))
        {
            new MainWindow().Show();
            return;
        }
        try
        {
            switch (e.Args)
            {
                case ["--dump", var car, var folder]:
                    CarPack.Read(System.IO.File.ReadAllBytes(car)).Dump(folder);
                    break;
                case ["--build", var json, var body, var tire, var wheel, var output]:
                    if (System.IO.File.Exists(output)) throw new System.IO.IOException("Choose a new output file.");
                    CarPack.FromFiles(json, body, tire, wheel).Save(output);
                    break;
                default: throw new ArgumentException("Use --dump CAR FOLDER or --build JSON BODY TIRE WHEEL OUTPUT.");
            }
            Shutdown(0);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); Shutdown(1); }
    }
}
