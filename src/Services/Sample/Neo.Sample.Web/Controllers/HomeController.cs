using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Neo.Web.Controllers;

namespace Neo.Sample.Web.Controllers;

public sealed class HomeController : NeoMvcControllerBase
{
    public IActionResult Index() => View();

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() => View(model: Activity.Current?.Id ?? HttpContext.TraceIdentifier);
}
