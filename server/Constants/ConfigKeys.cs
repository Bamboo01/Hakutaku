/*!************************************************************************
\file   ConfigKeys.cs
\author Choi Meng Yew
\par    choi.m@digipen.edu
\date   25th October 2026
\brief  This file defines the names of the settings read from configuration,
        such as the owner password and the SMTP settings. As environment
        variables the colon becomes a double underscore, so Smtp:Host is
        Smtp__Host.

        Read by OwnerSeeder, EmailSetup and SmtpEmailSender.
**************************************************************************/
namespace server.Constants
{
    // names of settings read from config. as env vars the colon becomes a double underscore
    // (Smtp:Host is Smtp__Host)
    public static class ConfigKeys
    {
        // owner account's password on first start. unset means one is generated and logged
        public const string AdminPassword = "HAKUTAKU_ADMIN_PASSWORD";

        public const string SmtpHost = "Smtp:Host";
        public const string SmtpPort = "Smtp:Port";
        public const string SmtpUser = "Smtp:User";
        public const string SmtpPassword = "Smtp:Password";
        public const string SmtpFrom = "Smtp:From";

        // used when Smtp:Port isn't set. 587 is the standard mail submission port
        public const int SmtpDefaultPort = 587;

        // the server browser (see ServerBrowserService). VerifyQueryPort (default true) makes hakutaku ping a
        // new listing's query port before showing it; turn it off only where the app can't send udp out.
        // AllowPrivateAddresses (default false, true in appsettings.Development.json) lets a loopback or lan
        // address be listed, which only makes sense on a dev machine. AllowKeyless (default true) is the kill
        // switch for community listings: off, keyless heartbeats get a 403 and keyless rows are hidden
        public const string BrowserVerifyQueryPort = "ServerBrowser:VerifyQueryPort";
        public const string BrowserAllowPrivateAddresses = "ServerBrowser:AllowPrivateAddresses";
        public const string BrowserAllowKeyless = "ServerBrowser:AllowKeyless";
    }
}
