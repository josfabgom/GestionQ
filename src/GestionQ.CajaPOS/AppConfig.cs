using System;
using System.IO;
using System.Windows.Forms;

namespace GestionQ.CajaPOS
{
    public static class AppConfig
    {
        private static string ConfigDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GestionQ");
        private static string ConfigFile = Path.Combine(ConfigDir, "server.txt");
        private static string DefaultTicketTypeFile = Path.Combine(ConfigDir, "default_ticket_type.txt");

        public static bool DefaultRequestElectronicInvoice
        {
            get
            {
                try
                {
                    if (File.Exists(DefaultTicketTypeFile))
                    {
                        var val = File.ReadAllText(DefaultTicketTypeFile).Trim();
                        if (val.Equals("ARCA", StringComparison.OrdinalIgnoreCase) || val.Equals("true", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                        if (val.Equals("INTERNO", StringComparison.OrdinalIgnoreCase) || val.Equals("false", StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }
                    }
                }
                catch { }
                return false; // Predeterminado: Ticket Interno
            }
            set
            {
                if (!Directory.Exists(ConfigDir)) Directory.CreateDirectory(ConfigDir);
                File.WriteAllText(DefaultTicketTypeFile, value ? "ARCA" : "INTERNO");
            }
        }

        public static string ServerUrl
        {
            get
            {
                if (File.Exists(ConfigFile))
                {
                    var url = File.ReadAllText(ConfigFile).Trim();
                    if (url.EndsWith("/")) url = url.TrimEnd('/');
                    if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        url = "http://" + url;
                    }
                    // Solo agregar puerto :5144 por defecto en HTTP cuando no se especificó puerto explícito (LAN o Tailscale)
                    if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && url.LastIndexOf(":") == url.IndexOf(":"))
                    {
                        url = url + ":5144";
                    }
                    return url;
                }
                return "http://localhost:5144";
            }
            set
            {
                if (!Directory.Exists(ConfigDir)) Directory.CreateDirectory(ConfigDir);
                File.WriteAllText(ConfigFile, value);
            }
        }
    }
}


