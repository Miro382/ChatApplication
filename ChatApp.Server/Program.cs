using ChatApp.Server;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

const string Url = "http://localhost:5210";
const int Port = 5210;

// Ak na porte už niečo počúva, skonči hneď s čitateľnou hláškou –
// bez pokusu o bind, ktorý by vypísal škaredú výnimku Kestrelu.
var portState = await ProbePortAsync(Url, Port);
if (portState != PortState.Free)
{
    if (portState == PortState.ChatAppServer)
    {
        int[] otherIds = Process.GetProcessesByName("ChatApp.Server")
            .Select(p => p.Id)
            .Where(id => id != Environment.ProcessId)
            .ToArray();
        string processInfo = otherIds.Length > 0 ? $" (proces {string.Join(", ", otherIds)})" : "";

        Console.WriteLine($"ChatApp server už beží{processInfo} – pravdepodobne ho automaticky spustila WPF aplikácia.");
        Console.WriteLine("Toto okno môžeš zavrieť, o všetko sa stará bežiaca inštancia.");
        Console.WriteLine();
        Console.WriteLine("Ak chceš server spustiť ručne (napríklad kvôli debugovaniu), najprv ukonči bežiacu");
        Console.WriteLine("inštanciu: minimalizovaná konzola „ChatApp.Server“ v taskbare alebo Správca úloh.");
    }
    else
    {
        Console.WriteLine("Port 5210 používa iný program. Zmeň adresu v ChatApp.Server/Program.cs (Url)");
        Console.WriteLine("a rovnako v ChatApp/Source/ServerConfig.cs (WebSocketUrl).");
    }
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Url);

var app = builder.Build();
app.UseWebSockets();

var hub = new ChatHub();

app.Map("/ws", async (HttpContext context) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("Tento endpoint prijíma len WebSocket pripojenia.");
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await hub.HandleConnectionAsync(socket, context.RequestAborted);
});

app.MapGet("/", () => "ChatApp WebSocket server beží. Klienti sa pripájajú na /ws.");

try
{
    await ServerDb.EnsureDatabaseAsync();
    Console.WriteLine("Databáza pripravená.");
}
catch (Exception ex)
{
    Console.WriteLine($"UPOZORNENIE: Databáza zatiaľ nie je dostupná ({ex.Message}).");
    Console.WriteLine("Skontroluj, či beží MySQL (docker compose up -d). Server to skúsi znova pri prvom pripojení.");
}

// hláška o behu až po skutočnom naštartovaní (úspešnom binde portu)
app.Lifetime.ApplicationStarted.Register(
    () => Console.WriteLine($"ChatApp server beží na {Url} (WebSocket: ws://localhost:5210/ws)"));

try
{
    app.Run();
}
catch (IOException ex) when (ex.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
{
    // dve inštancie odštartovali naraz (pretek s automatickým štartom z klienta)
    Console.WriteLine("Port 5210 medzitým obsadila iná inštancia – táto sa ukončí, o všetko sa stará tá bežiaca.");
}

static async Task<PortState> ProbePortAsync(string url, int port)
{
    // Jediný spoľahlivý test voľného portu je skúsiť ho obsadiť. (Pokus o PRIPOJENIE
    // na voľný localhost port môže na Windows visieť do timeoutu namiesto odmietnutia.)
    bool free = TryBind(IPAddress.Loopback, port)
                && (!Socket.OSSupportsIPv6 || TryBind(IPAddress.IPv6Loopback, port));
    if (free)
        return PortState.Free;

    // port je obsadený → zisti, či tam beží náš server (odpovedá známym textom)
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(2),
    };
    try
    {
        string body = await http.GetStringAsync(url);
        return body.Contains("ChatApp") ? PortState.ChatAppServer : PortState.OtherProgram;
    }
    catch
    {
        // niečo tam beží, ale neodpovedá ako ChatApp server
        return PortState.OtherProgram;
    }
}

static bool TryBind(IPAddress address, int port)
{
    try
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        listener.Stop();
        return true;
    }
    catch (SocketException)
    {
        return false;
    }
}

enum PortState { Free, ChatAppServer, OtherProgram }
