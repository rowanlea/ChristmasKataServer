using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using WebAPI.API;

namespace WebAPI.Pages;

public class AdminModel(IConfiguration configuration) : PageModel
{
    public string KeyHeader => AdminKey.Header;

    public IActionResult OnGet() => AdminKey.IsConfigured(configuration) ? Page() : NotFound();
}
