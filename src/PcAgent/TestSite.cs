using System.IO;
using System.Net;
using System.Text;

namespace PcAgent;

/// <summary>A small website that answers slowly, the way real ones do. Only the automatic tests use it.</summary>
sealed class TestSite : IDisposable
{
    public const string Home = "http://localhost:18735/";
    readonly HttpListener _web = new();
    readonly List<(string name, bool done)> _orders;
    readonly List<string> _saved = [];
    readonly int _slow;

    public TestSite(int orders = 0, int slow = 1500)
    {
        _slow = slow;
        _orders = Enumerable.Range(1, orders).Select(i => ($"Order {i}", false)).ToList();
        _web.Prefixes.Add(Home); _web.Start();
        _ = Task.Run(Serve);
    }

    public string Saved { get { lock (_saved) return string.Join(" ; ", _saved); } }
    public void Dispose() => _web.Close();

    async Task Serve()
    {
        while (true)
        {
            HttpListenerContext c;
            try { c = await _web.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => Answer(c));
        }
    }

    async Task Answer(HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath.Trim('/');
        try
        {
            if (c.Request.HttpMethod == "POST")
            {
                using var r = new StreamReader(c.Request.InputStream, Encoding.UTF8);
                var sent = (await r.ReadToEndAsync()).Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => WebUtility.UrlDecode(p.ElementAtOrDefault(1) ?? ""));
                lock (_saved)
                {
                    _saved.Add(string.Join("/", sent.Values));
                    if (sent.TryGetValue("order", out var o)) { var at = _orders.FindIndex(x => x.name == o); if (at >= 0) { if (path == "stay") _orders[at] = (o, true); else _orders.RemoveAt(at); } }
                }
                await Task.Delay(_slow);
                c.Response.Redirect(Home + path);
            }
            else
            {
                if (path == "slow") await Task.Delay(_slow);
                c.Response.ContentType = "text/html; charset=utf-8";
                await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><body style=\"font:16px sans-serif;padding:16px 24px\">" + Page(path)));
            }
            c.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException) { } // the browser moved on
    }

    string Page(string path)
    {
        lock (_saved)
            return path switch
            {
                "customers" => """
                    <title>Customers</title><form method=post>
                    <p><label>Full name<br><input name=n list=names></label></p>
                    <p><label>City<br><select name=c><option>Pune<option>Delhi<option>Chennai</select></label></p>
                    <p><label>Amount<br><input name=a></label></p>
                    <p><button>Add customer</button></p></form>
                    <datalist id=names><option>Bala Iyer<option>Bala Krishnan<option>Bala Murali<option>Bala Rao<option>Bala Subramanian<option>Balan Nair</datalist>
                    """ + $"<p>{_saved.Count} saved</p>",
                "dates" => "<title>Leave requests</title><form method=post><p><label>Start date <input type=date name=d></label></p><p><label>Reason <input name=a></label></p><p><button>Save</button></p></form>" + $"<p>{_saved.Count} saved</p>",
                "logon" => "<title>Customer portal</title><form method=post><p><label>User name<br><input name=u></label></p><p><label>Password<br><input type=password name=p></label></p><p><button>Log on</button></p></form>",
                // Saves in the background and empties its boxes only when the answer comes.
                "ajax" => """
                    <title>Quick entry</title><p><label>Full name<br><input id=n list=names></label></p><p><label>Amount<br><input id=a></label></p><p><button onclick="save()">Add entry</button></p><p id=o></p>
                    <datalist id=names><option>Bala Iyer<option>Bala Krishnan<option>Bala Murali<option>Bala Rao</datalist>
                    <script>let k=0;async function save(){await fetch("ajax",{method:"POST",body:"n="+encodeURIComponent(n.value)+"&a="+encodeURIComponent(a.value)});n.value="";a.value="";o.textContent=(++k)+" added"}</script>
                    """,
                // No table or list, just boxes on a page that leave a while after the click.
                "cards" => "<title>Requests to approve</title><h1>Requests</h1>" + string.Concat(_orders.Select(o => $"<div style=\"border:1px solid #ccc;padding:0 12px 12px;margin:8px 0;width:420px\"><h3>{o.name}</h3><button onclick=\"done(this)\">Approve</button> <button>Details</button></div>"))
                    + "<script>async function done(b){const d=b.parentNode;await fetch(\"cards\",{method:\"POST\",body:\"order=\"+encodeURIComponent(d.firstChild.textContent)});d.remove()}</script>",
                "orders" or "ask" or "stay" => "<title>Orders to approve</title><h1>Orders</h1><table><tr><th>Order<th>Status<th>Action</tr>" + string.Concat(_orders.Select(o =>
                    $"<tr><td>{o.name}<td>{(o.done ? "Approved" : "Waiting")}<td>" + (o.done ? "" : $"<form method=post{(path == "ask" ? " onsubmit=\"return confirm('Approve this order?')\"" : "")}><input type=hidden name=order value=\"{o.name}\"><button>Approve</button></form>") + "</tr>")) + "</table>",
                _ => $"<title>Page {path}</title><h1>This is page {path}</h1>"
            };
    }
}
