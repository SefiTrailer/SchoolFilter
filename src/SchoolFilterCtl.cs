using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Cache;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SchoolFilter.Controller
{
    internal static class Program
    {
        private const string DefaultFirebaseProjectId = "school-filter-2026";
        private const string DefaultRoomId = "yeshiva-lab";
        private const int SinkholePort = 9999;
        private static volatile int ActiveSinkholePort = 9999;
        private const string SystemAgentMutexName = "Global\\SchoolFilterSystemAgentMutex_v372";
        private const string SinkholeMutexName = "Global\\SchoolFilterSinkholeMutex_v372";

        private static readonly string InstallDir = ResolveInstallDir();

        private static string ResolveInstallDir()
        {
            try
            {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrEmpty(exeDir) && File.Exists(Path.Combine(exeDir, "config.ini")))
                {
                    return exeDir;
                }
            }
            catch {}
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "SchoolFilter"
            );
        }

        private static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SchoolFilter"
        );

        private static readonly string StateFilePath = Path.Combine(DataDir, "state.txt");
        private static readonly string CachedPacFilePath = Path.Combine(DataDir, "cached_room_filter.pac");
        private static readonly string LastCommandFilePath = Path.Combine(DataDir, "last_cmd.txt");
        private static readonly string LastSysCommandFilePath = Path.Combine(DataDir, "last_sys_cmd.txt");

        // Dynamic Room State served by local Sinkhole + PAC Server on 127.0.0.1:9999
        private static volatile string CurrentPacScript = null;
        private static volatile string CurrentRoomDisplayLabel = "ישיבת נשמת התורה — חדר מחשבים";
        private static List<string> CurrentRoomWhitelist = new List<string>
        {
            "one-class.co.il",
            "gemini.google.com",
            "copilot.microsoft.com",
            "classroom.google.com",
            "edu.gov.il",
            "education.gov.il",
            "docs.google.com",
            "drive.google.com"
        };
        private static volatile List<string> CurrentEffectivePacWhitelist = new List<string>();

        private static readonly string LastKilledGameFilePath = Path.Combine(DataDir, "last_killed_game.txt");
        private static readonly string RemovedGameExtensionsFilePath = Path.Combine(DataDir, "removed_game_extensions.txt");

        // Background telemetry/CDN domains that browsers request automatically without user navigation.
        private static readonly string[] SilentTelemetryDomains = new string[]
        {
            "googleapis.com", "gstatic.com", "google.com", "gvt1.com", "gvt2.com", "1e100.net",
            "microsoft.com", "windows.com", "windowsupdate.com", "live.com", "msn.com", "bing.com",
            "msedge.net", "office.com", "office365.com", "office.net", "skype.com", "sfx.ms",
            "azureedge.net", "trafficmanager.net", "visualstudio.com", "aka.ms", "windows.net",
            "msftconnecttest.com", "msftncsi.com", "msauth.net", "msftauth.net", "bing.net",
            "cloudflare.com", "cloudflare-dns.com", "amazonaws.com", "akamai.net", "akamaihd.net",
            "akamaized.net", "cloudfront.net", "b-cdn.net", "fastlylb.net",
            "edgekey.net", "edgesuite.net", "fastly.net", "digicert.com", "lencr.org", "sectigo.com",
            "verisign.com", "globalsign.com", "identrust.com", "pki.goog", "ocsp", "crl",
            "doubleclick.net", "googlesyndication.com", "googleadservices.com", "google-analytics.com",
            "googletagmanager.com", "adnxs.com", "rubiconproject.com", "criteo.com", "taboola.com",
            "outbrain.com", "scorecardresearch.com", "amazon-adsystem.com", "casalemedia.com",
            "pubmatic.com", "openx.net", "demdex.net", "krxd.net", "rlcdn.com", "bidswitch.net",
            "sharethrough.com", "smartadserver.com", "clarity.ms", "hotjar.com", "sentry.io",
            "datadoghq.com", "newrelic.com", "jsdelivr.net", "unpkg.com", "fontawesome.com",
            "typekit.net", "wp.com", "gravatar.com", "ytimg.com", "ggpht.com", "fbcdn.net",
            "facebook.net", "licdn.com", "twimg.com", "pinimg.com", "yahoo.com", "yimg.com",
            "mozilla.org", "mozilla.com", "mozilla.net", "firefox.com",
            "supabase.co", "supabase.in", "r2.dev", "lovable.dev",
            "googleusercontent.com", "withgoogle.com", "recaptcha.net",
            "opera.com", "brave.com", "localhost", "127.0.0.1"
        };

        // Installed desktop games & game launchers closed automatically during class
        private static readonly Dictionary<string, string> BlockedGameProcesses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "RobloxPlayerBeta", "Roblox" },
            { "RobloxPlayerLauncher", "Roblox" },
            { "RobloxStudioBeta", "Roblox Studio" },
            { "Windows10Universal", "Roblox (Windows App)" },
            { "Minecraft", "Minecraft" },
            { "MinecraftLauncher", "Minecraft Launcher" },
            { "Minecraft.Windows", "Minecraft" },
            { "TLauncher", "Minecraft (TLauncher)" },
            { "Lunar Client", "Minecraft (Lunar Client)" },
            { "Badlion Client", "Minecraft (Badlion)" },
            { "FortniteClient-Win64-Shipping", "Fortnite" },
            { "FortniteLauncher", "Fortnite" },
            { "EpicGamesLauncher", "Epic Games" },
            { "RocketLeague", "Rocket League" },
            { "FallGuys_client_game", "Fall Guys" },
            { "steam", "Steam" },
            { "cs2", "Counter-Strike 2" },
            { "csgo", "Counter-Strike" },
            { "cstrike", "Counter-Strike 1.6" },
            { "dota2", "Dota 2" },
            { "hl2", "Half-Life / Source Game" },
            { "hl", "Half-Life" },
            { "gta5", "GTA V" },
            { "PlayGTAV", "GTA V" },
            { "gta_sa", "GTA San Andreas" },
            { "gta-vc", "GTA Vice City" },
            { "gta3", "GTA III" },
            { "FiveM", "FiveM (GTA RP)" },
            { "RiotClientServices", "Riot Games" },
            { "RiotClientUx", "Riot Games" },
            { "VALORANT", "Valorant" },
            { "VALORANT-Win64-Shipping", "Valorant" },
            { "LeagueClient", "League of Legends" },
            { "LeagueClientUx", "League of Legends" },
            { "League of Legends", "League of Legends" },
            { "Battle.net", "Battle.net" },
            { "Overwatch", "Overwatch" },
            { "Hearthstone", "Hearthstone" },
            { "EADesktop", "EA Play" },
            { "Origin", "Origin Games" },
            { "Among Us", "Among Us" },
            { "GenshinImpact", "Genshin Impact" },
            { "StarRail", "Honkai: Star Rail" },
            { "HD-Player", "BlueStacks Android Emulator" },
            { "Bluestacks", "BlueStacks" },
            { "LDPlayer", "LDPlayer Emulator" },
            { "dnplayer", "LDPlayer Emulator" },
            { "Nox", "Nox Emulator" },
            { "MEmu", "MEmu Emulator" },
            { "icytower", "Icy Tower" },
            { "icytower13", "Icy Tower" },
            { "icytower14", "Icy Tower" },
            { "icytower15", "Icy Tower" },
            { "lf2", "Little Fighter 2" },
            { "ChickenInvaders", "Chicken Invaders" },
            { "CI2", "Chicken Invaders 2" },
            { "CI3", "Chicken Invaders 3" },
            { "CI4", "Chicken Invaders 4" },
            { "CI5", "Chicken Invaders 5" },
            { "ra2", "Command & Conquer: Red Alert 2" },
            { "yuri", "Red Alert 2: Yuri's Revenge" },
            { "gamemd", "Red Alert 2" },
            { "generals", "Command & Conquer: Generals" },
            { "empires2", "Age of Empires II" },
            { "age2_x1", "Age of Empires II" },
            { "AoE2DE", "Age of Empires II" },
            { "AoE2DE_s", "Age of Empires II" },
            { "Stronghold", "Stronghold" },
            { "StrongholdCrusader", "Stronghold Crusader" },
            { "Crusader", "Stronghold Crusader" },
            { "Worms", "Worms" },
            { "WA", "Worms Armageddon" },
            { "WWP", "Worms World Party" },
            { "Claw", "Captain Claw" },
            { "jazz2", "Jazz Jackrabbit 2" },
            { "dave", "Dangerous Dave" },
            { "dosbox", "DOSBox Game Emulator" },
            { "retroarch", "RetroArch Emulator" },
            { "mame", "MAME Arcade Emulator" },
            { "project64", "Project64 Emulator" },
            { "dolphin", "Dolphin Emulator" },
            { "pcsx2", "PCSX2 Emulator" },
            { "ppsspp", "PPSSPP Emulator" },
            { "PPSSPPWindows", "PPSSPP Emulator" },
            { "PPSSPPWindows64", "PPSSPP Emulator" },
            { "GeometryDash", "Geometry Dash" },
            { "Undertale", "Undertale" },
            { "Cuphead", "Cuphead" },
            { "Terraria", "Terraria" },
            { "Brawlhalla", "Brawlhalla" },
            { "Hollow Knight", "Hollow Knight" },
            { "Celeste", "Celeste" },
            { "Subnautica", "Subnautica" },
            { "PlantsVsZombies", "Plants vs. Zombies" },
            { "popcapgame1", "Plants vs. Zombies" },
            { "Zuma", "Zuma" },
            { "Bejeweled", "Bejeweled" },
            { "dxball", "DX-Ball" },
            { "blobby", "Blobby Volley" },
            { "TrackMania", "TrackMania" },
            { "TmForever", "TrackMania" },
            { "eurotrucks2", "Euro Truck Simulator 2" },
            { "speed", "Need for Speed" },
            { "nfsw", "Need for Speed" },
            { "nfs", "Need for Speed" },
            { "fifa", "FIFA" },
            { "FC24", "EA Sports FC 24" },
            { "FC25", "EA Sports FC 25" },
            { "pes", "Pro Evolution Soccer" },
            { "NBA2K", "NBA 2K" },
            { "iw3sp", "Call of Duty 4" },
            { "iw3mp", "Call of Duty 4" },
            { "iw4sp", "Call of Duty: Modern Warfare 2" },
            { "iw4mp", "Call of Duty: Modern Warfare 2" },
            { "cod", "Call of Duty" },
            { "warcraft", "Warcraft" },
            { "war3", "Warcraft III" },
            { "starcraft", "StarCraft" },
            { "Solitaire", "Solitaire" },
            { "WinMine", "Minesweeper" },
            { "MineSweeper", "Minesweeper" },
            { "Pinball", "3D Pinball" },
            { "ChessTitans", "Chess Titans" },
            { "PurblePlace", "Purble Place" },
            { "FreeCell", "FreeCell" },
            { "SpiderSolitaire", "Spider Solitaire" },
            { "Hearts", "Hearts" },
            { "Mahjong", "Mahjong" },

            // VPN & Proxy Bypasser processes
            { "psiphon", "Psiphon VPN" },
            { "psiphon3", "Psiphon VPN" },
            { "ultrasurf", "Ultrasurf Proxy" },
            { "u995", "Ultrasurf Proxy" },
            { "u1000", "Ultrasurf Proxy" },
            { "windscribe", "Windscribe VPN" },
            { "protonvpn", "ProtonVPN" },
            { "openvpn", "OpenVPN" },
            { "wireguard", "WireGuard VPN" },
            { "warp-svc", "Cloudflare WARP VPN" },
            { "warp-taskbar", "Cloudflare WARP VPN" },
            { "Cloudflare WARP", "Cloudflare WARP VPN" },
            { "tor", "Tor Browser / Onion Proxy" },
            { "torbrowser", "Tor Browser" },
            { "lantern", "Lantern Proxy" },
            { "freegate", "Freegate Proxy" },
            { "outline", "Outline VPN" },

            // Additional Local Games & Emulators
            { "osu!", "osu! Rhythm Game" },
            { "osu", "osu! Rhythm Game" },
            { "Brotato", "Brotato" },
            { "VampireSurvivors", "Vampire Survivors" },
            { "Stumble Guys", "Stumble Guys" },
            { "StumbleGuys", "Stumble Guys" },
            { "samp", "GTA San Andreas Multiplayer (SAMP)" },
            { "mta_sa", "Multi Theft Auto (MTA)" },
            { "Multi Theft Auto", "Multi Theft Auto (MTA)" },
            { "proxy_sa", "GTA SAMP Proxy" },
            { "PrismLauncher", "Minecraft (PrismLauncher)" },
            { "MultiMC", "Minecraft (MultiMC)" },
            { "CurseForge", "CurseForge Game Mod Manager" },
            { "ModrinthApp", "Modrinth Minecraft" },
            { "flashplayer", "Adobe Flash Player Game" },
            { "flashplayer_32_sa", "Flash Player Game" },
            { "SAFlashPlayer", "Flash Player Game" },
            { "VisualBoyAdvance", "VisualBoyAdvance (GBA Emulator)" },
            { "VisualBoyAdvance-M", "VBA-M Emulator" },
            { "vba", "GBA Emulator" },
            { "mGBA", "mGBA Game Boy Emulator" },
            { "DeSmuME", "DeSmuME Nintendo DS Emulator" },
            { "melonDS", "melonDS Nintendo DS Emulator" },
            { "snes9x", "Snes9x SNES Emulator" },
            { "snes9x-x64", "Snes9x SNES Emulator" },
            { "zsnesw", "ZSNES SNES Emulator" },
            { "fceux", "FCEUX NES Emulator" },
            { "Nestopia", "Nestopia NES Emulator" },
            { "epsxe", "ePSXe PlayStation Emulator" },
            { "DuckStation", "DuckStation PS1 Emulator" },
            { "Citra", "Citra 3DS Emulator" },
            { "yuzu", "Yuzu Switch Emulator" },
            { "ryujinx", "Ryujinx Switch Emulator" },
            { "RPCS3", "RPCS3 PS3 Emulator" },
            { "xemu", "Xemu Xbox Emulator" },
            { "Cemu", "Cemu Wii U Emulator" },
            { "teeworlds", "Teeworlds" },
            { "DDNet", "DDNet" },
            { "xonotic", "Xonotic" },
            { "openttd", "OpenTTD" },
            { "OpenRA.Game", "OpenRA" },
            { "assaultcube", "AssaultCube" },
            { "supertuxkart", "SuperTuxKart" },
            { "CrossyRoad", "Crossy Road" },
            { "AngryBirds", "Angry Birds" },
            { "CutTheRope", "Cut the Rope" },
            { "BadPiggies", "Bad Piggies" },

            // Microsoft Store & Windows Gaming Platform
            { "WinStore.App", "חנות האפליקציות של מייקרוסופט (Microsoft Store)" },
            { "XboxApp", "Xbox Gaming App" },
            { "XboxPcApp", "Xbox Gaming App" },
            { "XboxGameBar", "Xbox Game Bar" },
            { "GameBar", "Xbox Game Bar" },
            { "GameBarFT", "Xbox Game Bar" },
            { "GameBarPresenceWriter", "Xbox Game Bar" },

            // Asphalt & Gameloft Windows Store Games
            { "Asphalt9_w10_x64_rtl", "Asphalt 9: Legends" },
            { "Asphalt9_w10_x86_rtl", "Asphalt 9: Legends" },
            { "Asphalt9_gdk_x64_rtl", "Asphalt Legends Unite" },
            { "Asphalt9_Steam_x64_rtl", "Asphalt Legends Unite" },
            { "Asphalt9_w8", "Asphalt 9: Legends" },
            { "Asphalt9", "Asphalt 9: Legends" },
            { "Asphalt8_w10_x64_rtl", "Asphalt 8: Airborne" },
            { "Asphalt8_w8_x64_rtl", "Asphalt 8: Airborne" },
            { "Asphalt8_Win10_x64", "Asphalt 8: Airborne" },
            { "Asphalt8_Steam_x64_rtl", "Asphalt 8: Airborne" },
            { "Asphalt8_w8", "Asphalt 8: Airborne" },
            { "Asphalt8", "Asphalt 8: Airborne" },
            { "AsphaltLegends_x64_rtl", "Asphalt Legends Unite" },
            { "AsphaltLegendsUnite_x64_rtl", "Asphalt Legends Unite" },
            { "AsphaltLegends", "Asphalt Legends Unite" },
            { "AsphaltLegendsUnite", "Asphalt Legends Unite" },
            { "AsphaltXtreme", "Asphalt Xtreme" },
            { "AMS", "Asphalt Xtreme" },
            { "Asphalt_w10", "Asphalt" },
            { "Asphalt", "Asphalt" },
            { "A9", "Asphalt 9" },
            { "ModernCombat5", "Modern Combat 5" },
            { "MC5", "Modern Combat 5" },
            { "SniperFury", "Sniper Fury" },
            { "MinionRush", "Minion Rush" },
            { "DragonManiaLegends", "Dragon Mania Legends" },
            { "DML", "Dragon Mania Legends" },

            // Additional popular Microsoft Store Games
            { "HillClimbRacing", "Hill Climb Racing" },
            { "HillClimbRacing2", "Hill Climb Racing 2" },
            { "SubwaySurfers", "Subway Surfers" },
            { "SubwaySurfers_uwp", "Subway Surfers" },
            { "CandyCrushSaga", "Candy Crush Saga" },
            { "CandyCrushSodaSaga", "Candy Crush Soda" },
            { "CandyCrushFriends", "Candy Crush Friends" },
            { "FarmHeroesSaga", "Farm Heroes Saga" },
            { "AngryBirds2", "Angry Birds 2" },
            { "AngryBirdsClassic", "Angry Birds" },
            { "FruitNinja", "Fruit Ninja" },
            { "TempleRun", "Temple Run" },
            { "TempleRun2", "Temple Run 2" },
            { "SonicDash", "Sonic Dash" },
            { "ForzaHorizon4", "Forza Horizon 4" },
            { "ForzaHorizon5", "Forza Horizon 5" },
            { "ForzaMotorsport", "Forza Motorsport" },
            { "wotblitz", "World of Tanks Blitz" },
            { "MagicTiles3", "Magic Tiles 3" },
            { "PixelGun3D", "Pixel Gun 3D" },
            { "MicrosoftSolitaireCollection", "Solitaire Collection" },
            { "MicrosoftMinesweeper", "Microsoft Minesweeper" },
            { "MicrosoftMahjong", "Microsoft Mahjong" },
            { "RobloxPlayer", "Roblox" },
            { "Roblox", "Roblox" },

            // Additional Game Launchers, Indie/HTML Game Engines, Emulators & Gaming Browsers (v3.7.0)
            { "itch", "itch.io Game Client" },
            { "GalaxyClient", "GOG Galaxy" },
            { "UbisoftConnect", "Ubisoft Connect" },
            { "upc", "Ubisoft Connect" },
            { "UplayWebCore", "Ubisoft Connect" },
            { "Overwolf", "Overwolf Gaming" },
            { "OverwolfBrowser", "Overwolf Gaming" },
            { "WeMod", "WeMod Game Trainer" },
            { "CheatEngine", "Cheat Engine" },
            { "cheatengine-x86_64", "Cheat Engine" },
            { "ATLauncher", "Minecraft (ATLauncher)" },
            { "GDLauncher", "Minecraft (GDLauncher)" },
            { "SKlauncher", "Minecraft (SKlauncher)" },
            { "PolyMC", "Minecraft (PolyMC)" },
            { "Playnite.DesktopApp", "Playnite Game Launcher" },
            { "Heroic", "Heroic Games Launcher" },
            { "Scratch", "Scratch Desktop" },
            { "Scratch Desktop", "Scratch Desktop" },
            { "Scratch 3", "Scratch 3" },
            { "TurboWarp", "TurboWarp Game Engine" },
            { "GDevelop", "GDevelop Game Engine" },
            { "Godot", "Godot Game Engine" },
            { "love", "LOVE2D Game Engine" },
            { "pico8", "PICO-8 Fantasy Console" },
            { "tic80", "TIC-80 Fantasy Console" },
            { "ruffle", "Ruffle Flash Game Emulator" },
            { "ruffle_desktop", "Ruffle Flash Game Emulator" },
            { "nw", "NW.js Local HTML Game" },
            { "nwjs", "NW.js Local HTML Game" },
            { "AmongUs", "Among Us" },
            { "FallGuys", "Fall Guys" },
            { "BrawlStars", "Brawl Stars" },
            { "ClashRoyale", "Clash Royale" },
            { "ClashOfClans", "Clash of Clans" },
            { "Stardew Valley", "Stardew Valley" },
            { "StardewValley", "Stardew Valley" },
            { "Hades", "Hades" },
            { "DeadCells", "Dead Cells" },
            { "SlayTheSpire", "Slay the Spire" },
            { "Balatro", "Balatro" },
            { "Lethal Company", "Lethal Company" },
            { "Palworld", "Palworld" },
            { "Factorio", "Factorio" },
            { "RimWorld", "RimWorld" },
            { "portal2", "Portal 2" },
            { "left4dead2", "Left 4 Dead 2" },
            { "gmod", "Garry's Mod" },
            { "garrysmod", "Garry's Mod" },
            { "RustClient", "Rust" },
            { "ShooterGame", "ARK / Unreal Shooter" },
            { "r5apex", "Apex Legends" },
            { "TslGame", "PUBG" },
            { "WorldOfTanks", "World of Tanks" },
            { "aces", "War Thunder" },
            { "WorldOfWarships", "World of Warships" },
            { "ZenlessZoneZero", "Zenless Zone Zero" },
            { "WutheringWaves", "Wuthering Waves" },
            { "StepMania", "StepMania" },
            { "CloneHero", "Clone Hero" },
            { "FridayNightFunkin", "Friday Night Funkin'" },
            { "Funkin", "Friday Night Funkin'" },
            { "PoppyPlaytime", "Poppy Playtime" },
            { "BaldisBasics", "Baldi's Basics" },
            { "PeoplePlayground", "People Playground" },
            { "BeamNG.drive", "BeamNG.drive" },
            { "BeamNG.drive.x64", "BeamNG.drive" },
            { "AssettoCorsa", "Assetto Corsa" },
            { "eFootball", "eFootball" },
            { "Krunker", "Krunker.io Client" },
            { "Official Krunker.io Client", "Krunker.io Client" },
            { "Mindustry", "Mindustry" },
            { "0ad", "0 A.D." },
            { "pyrogenesis", "0 A.D." },
            { "wesnoth", "Battle for Wesnoth" },
            { "freeciv", "Freeciv" },
            { "hedgewars", "Hedgewars" },
            { "minetest", "Minetest / Luanti" },
            { "luanti", "Luanti" },
            { "veloren-voxygen", "Veloren" },
            { "MuMuPlayer", "MuMu Android Emulator" },
            { "NemuPlayer", "MuMu Android Emulator" },
            { "GameLoop", "GameLoop Emulator" },
            { "AndroidEmulator", "GameLoop / Android Emulator" },
            { "AndroidEmulatorEn", "GameLoop / Android Emulator" },
            { "AndroidEmulatorEx", "GameLoop / Android Emulator" },
            { "SmartGaGa", "SmartGaGa Emulator" },
            { "WsaClient", "Windows Subsystem for Android" },
            { "opera_gx", "Opera GX Gaming Browser" },
            { "operagx", "Opera GX Gaming Browser" },
            { "vivaldi", "Vivaldi (Unmanaged Browser)" },
            { "librewolf", "LibreWolf (Unmanaged Browser)" },
            { "waterfox", "Waterfox (Unmanaged Browser)" },
            { "floorp", "Floorp (Unmanaged Browser)" },
            { "thorium", "Thorium (Unmanaged Browser)" },
            { "maxthon", "Maxthon (Unmanaged Browser)" },
            { "palemoon", "Pale Moon (Unmanaged Browser)" },
            { "seamonkey", "SeaMonkey (Unmanaged Browser)" },
            { "yandex", "Yandex Browser (Unmanaged)" },
            { "zen", "Zen Browser (Unmanaged)" }
        };

        // Known safe system, office, programming, and school processes that must never be killed by heuristic game checks
        private static readonly HashSet<string> SafeNonGameProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Idle", "System", "Registry", "smss", "csrss", "wininit", "services", "lsass", "svchost",
            "fontdrvhost", "winlogon", "dwm", "spoolsv", "explorer", "sihost", "taskhostw", "taskmgr",
            "RuntimeBroker", "ApplicationFrameHost", "SystemSettings", "SearchHost", "SearchApp",
            "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "ctfmon", "dllhost",
            "WmiPrvSE", "audiodg", "conhost", "cmd", "powershell", "pwsh", "wt", "msiexec", "regedit",
            "mmc", "control", "schtasks", "netsh", "icacls", "taskkill", "ping", "wmic", "gpupdate",
            "SchoolFilterCtl", "SchoolFilter_Setup", "Uninstall",
            "chrome", "msedge", "firefox", "brave", "opera", "iexplore", "msedgewebview2",
            "GoogleUpdate", "MicrosoftEdgeUpdate",
            "winword", "excel", "powerpnt", "onenote", "outlook", "mspub", "msaccess", "lync", "Teams",
            "Acrobat", "AcroRd32", "FoxitReader", "SumatraPDF",
            "notepad", "notepad++", "Code", "devenv", "pycharm64", "idea64", "eclipse", "netbeans",
            "python", "pythonw", "node", "git", "dotnet", "csc",
            "veyon-service", "veyon-server", "veyon-worker", "veyon-master", "veyon-configurator", "veyon-cli",
            "AnyDesk", "TeamViewer", "TeamViewer_Service", "Zoom", "vlc", "wmplayer", "mspaint",
            "calc", "CalculatorApp", "SnippingTool", "ScreenSketch", "SecurityHealthService",
            "SecurityHealthSystray", "MsMpEng", "NisSrv", "OneDrive", "BarIlan", "Responsa",
            "Otzar", "OtzarHaHochma", "ToratEmet", "Tag", "InDesign", "Photoshop", "Illustrator"
        };

        public const int INTERNET_OPTION_PER_CONNECTION_OPTION = 75;
        public const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        public const int INTERNET_OPTION_REFRESH = 37;

        public const int INTERNET_PER_CONN_FLAGS = 1;
        public const int INTERNET_PER_CONN_PROXY_SERVER = 2;
        public const int INTERNET_PER_CONN_PROXY_BYPASS = 3;
        public const int INTERNET_PER_CONN_AUTOCONFIG_URL = 4;

        public const int PROXY_TYPE_DIRECT = 0x00000001;
        public const int PROXY_TYPE_PROXY = 0x00000002;
        public const int PROXY_TYPE_AUTO_PROXY_URL = 0x00000004;
        public const int PROXY_TYPE_AUTO_DETECT = 0x00000008;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct INTERNET_PER_CONN_OPTION
        {
            public int dwOption;
            public INTERNET_PER_CONN_OPTION_VALUE Value;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INTERNET_PER_CONN_OPTION_VALUE
        {
            [FieldOffset(0)]
            public int dwValue;
            [FieldOffset(0)]
            public IntPtr pszValue;
            [FieldOffset(0)]
            public System.Runtime.InteropServices.ComTypes.FILETIME ftValue;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct INTERNET_PER_CONN_OPTION_LIST
        {
            public int dwSize;
            public IntPtr pszConnection;
            public int dwOptionCount;
            public int dwOptionError;
            public IntPtr pOptions;
        }

        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);
        private const uint WM_SETTINGCHANGE = 0x001A;
        private const uint WM_CLOSE = 0x0010;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const ushort VK_SHIFT = 0x10;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_MENU = 0x12;
        private const ushort VK_LWIN = 0x5B;
        private const ushort VK_RWIN = 0x5C;
        private const ushort VK_W = 0x57;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        private static extern int DnsFlushResolverCache();

        private static volatile bool IsFilterCurrentlyEnforced = true;
        private static volatile bool IsBlockLocalCodeCurrentlyEnforced = true;
        private static DateTime LastNotificationTime = DateTime.MinValue;
        private static string LastNotifiedTarget = "";
        private static string LastSeenKilledGameToken = "";
        private static DateTime LastTabCloseTime = DateTime.MinValue;
        private static IntPtr LastTabCloseHwnd = IntPtr.Zero;
        private static readonly object NotificationLock = new object();
        private static readonly object RemovedExtensionsLock = new object();
        private static int IsGameUninstallSweepRunning = 0;
        private static DateTime LastGameUninstallSweepUtc = DateTime.MinValue;
        private static readonly Dictionary<string, string> ProcessCommandLineCache = new Dictionary<string, string>();

        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string action = (args.Length > 0) ? args[0].Trim().ToLowerInvariant() : "block";

            try
            {
                if (action == "sinkhole")
                {
                    RunSinkholeAndCloudSyncDaemon();
                    return 0;
                }
                else if (action == "system-agent")
                {
                    if (!IsAdministrator()) return 5;
                    RunSystemAgentDaemon();
                    return 0;
                }
                else if (action == "notify")
                {
                    bool createdPopupNew;
                    using (Mutex popupMutex = CreateScopedMutex("Local\\SchoolFilterNotifyPopupMutex", out createdPopupNew, false))
                    {
                        if (popupMutex == null || !createdPopupNew)
                        {
                            return 0;
                        }
                        string targetName = (args.Length > 1) ? args[1] : "אתר לא מורשה";
                        string blockMode = (args.Length > 2) ? args[2] : "web";
                        string roomLabel = (args.Length > 3) ? args[3] : GetConfiguredRoomDisplayLabel();
                        string csvWhitelist = (args.Length > 4) ? args[4] : "one-class.co.il,gemini.google.com,copilot.microsoft.com,classroom.google.com,edu.gov.il";
                        Application.Run(new ClassroomBlockNotificationForm(targetName, blockMode, roomLabel, csvWhitelist));
                    }
                    return 0;
                }
                else if (action == "watchdog")
                {
                    bool createdWatchdog;
                    using (Mutex wdMutex = CreateScopedMutex("Local\\SchoolFilterUserWatchdogMutex", out createdWatchdog, false))
                    {
                        if (wdMutex == null || !createdWatchdog)
                        {
                            return 0;
                        }

                        if (ReadLocalOverride() != "allow")
                        {
                            EnableFilter();
                        }
                        else
                        {
                            EnsureSinkholeRunning();
                        }

                        RunUserSessionWatchdogLoop();
                    }
                    return 0;
                }
                else if (action == "stop-sinkhole")
                {
                    if (!IsAdministrator()) return 5;
                    return 0;
                }
                else if (action == "allow" || action == "unblock" || action == "off" || action == "restore")
                {
                    // Security hardening: only Administrators / SYSTEM may disable the filter locally
                    if (!IsAdministrator())
                    {
                        return 5;
                    }
                    SaveLocalOverride("allow");
                    try
                    {
                        if (File.Exists(CachedPacFilePath))
                        {
                            string c = File.ReadAllText(CachedPacFilePath, Encoding.ASCII);
                            if (c.Contains("var FILTER_ENABLED = true;"))
                            {
                                File.WriteAllText(CachedPacFilePath, c.Replace("var FILTER_ENABLED = true;", "var FILTER_ENABLED = false;"), Encoding.ASCII);
                            }
                        }
                    }
                    catch {}
                    DisableFilter(false);
                }
                else if (action == "uninstall-cleanup")
                {
                    if (!IsAdministrator())
                    {
                        return 5;
                    }
                    DisableFilter(true);
                }
                else
                {
                    if (IsAdministrator())
                    {
                        SaveLocalOverride("block");
                        try
                        {
                            if (File.Exists(CachedPacFilePath))
                            {
                                string c = File.ReadAllText(CachedPacFilePath, Encoding.ASCII);
                                if (c.Contains("var FILTER_ENABLED = false;"))
                                {
                                    File.WriteAllText(CachedPacFilePath, c.Replace("var FILTER_ENABLED = false;", "var FILTER_ENABLED = true;"), Encoding.ASCII);
                                }
                            }
                        }
                        catch {}
                    }
                    EnableFilter();
                }
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        private static bool IsAdministrator()
        {
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (identity.IsSystem) return true;
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        private static Mutex CreateScopedMutex(string name, out bool createdNew, bool systemAndAdminsOnly)
        {
            createdNew = false;
            try
            {
                MutexSecurity security = new MutexSecurity();
                security.SetAccessRuleProtection(true, false);

                security.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    MutexRights.FullControl,
                    AccessControlType.Allow
                ));
                security.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    MutexRights.FullControl,
                    AccessControlType.Allow
                ));

                // Always grant BuiltinUsers Synchronize and ReadPermissions across sessions so any session can check status
                security.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    MutexRights.Synchronize | MutexRights.ReadPermissions,
                    AccessControlType.Allow
                ));

                if (!systemAndAdminsOnly)
                {
                    SecurityIdentifier currentSid = WindowsIdentity.GetCurrent().User;
                    if (currentSid != null)
                    {
                        security.AddAccessRule(new MutexAccessRule(
                            currentSid,
                            MutexRights.FullControl,
                            AccessControlType.Allow
                        ));
                    }
                }

                return new Mutex(true, name, out createdNew, security);
            }
            catch (UnauthorizedAccessException)
            {
                createdNew = false;
                return null;
            }
            catch
            {
                try
                {
                    return new Mutex(true, name, out createdNew);
                }
                catch
                {
                    createdNew = false;
                    return null;
                }
            }
        }

        private static void LockDataDirectoryPermissions()
        {
            if (!IsAdministrator()) return;
            try
            {
                if (!Directory.Exists(DataDir))
                {
                    Directory.CreateDirectory(DataDir);
                }

                DirectoryInfo dInfo = new DirectoryInfo(DataDir);
                DirectorySecurity dSecurity = new DirectorySecurity();
                dSecurity.SetAccessRuleProtection(true, false);

                dSecurity.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                ));
                dSecurity.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                ));
                dSecurity.AddAccessRule(new FileSystemAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    FileSystemRights.ReadAndExecute,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow
                ));

                dInfo.SetAccessControl(dSecurity);

                foreach (string filePath in Directory.GetFiles(DataDir))
                {
                    try
                    {
                        FileInfo fInfo = new FileInfo(filePath);
                        FileSecurity fSecurity = new FileSecurity();
                        fSecurity.SetAccessRuleProtection(true, false);
                        fSecurity.AddAccessRule(new FileSystemAccessRule(
                            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                            FileSystemRights.FullControl,
                            AccessControlType.Allow
                        ));
                        fSecurity.AddAccessRule(new FileSystemAccessRule(
                            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                            FileSystemRights.FullControl,
                            AccessControlType.Allow
                        ));
                        fSecurity.AddAccessRule(new FileSystemAccessRule(
                            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                            FileSystemRights.ReadAndExecute,
                            AccessControlType.Allow
                        ));
                        fInfo.SetAccessControl(fSecurity);
                    }
                    catch {}
                }
            }
            catch {}
        }

        private static bool IsSystemAgentRunning()
        {
            try
            {
                using (Mutex m = Mutex.OpenExisting(SystemAgentMutexName, MutexRights.Synchronize))
                {
                    return true;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSinkholeRunning()
        {
            foreach (string mutexName in new string[] {
                "Global\\SchoolFilterSinkholeMutex_v371",
                "Global\\SchoolFilterSinkholeMutex_v370",
                "Global\\SchoolFilterSinkholeMutex_v362",
                "Global\\SchoolFilterSinkholeMutex_v361",
                "Global\\SchoolFilterSinkholeMutex_v360",
                "Global\\SchoolFilterSinkholeMutex_v350",
                "Local\\SchoolFilterSinkholeMutex_v360",
                SinkholeMutexName
            })
            {
                try
                {
                    using (Mutex m = Mutex.OpenExisting(mutexName, MutexRights.Synchronize))
                    {
                        return true;
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
                catch {}
            }
            return false;
        }

        private static volatile string InMemoryOverrideMode = null;

        private static void SaveLocalOverride(string mode)
        {
            if (!IsAdministrator() &&
                !string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(mode, "block", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            InMemoryOverrideMode = (mode ?? "auto").Trim().ToLowerInvariant();
            try
            {
                if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                if (File.Exists(StateFilePath))
                {
                    File.SetAttributes(StateFilePath, FileAttributes.Normal);
                }
                File.WriteAllText(StateFilePath, InMemoryOverrideMode);
            }
            catch {}
        }

        private static string ReadLocalOverride()
        {
            if (!string.IsNullOrEmpty(InMemoryOverrideMode))
            {
                return InMemoryOverrideMode;
            }
            try
            {
                if (File.Exists(StateFilePath))
                {
                    return File.ReadAllText(StateFilePath).Trim().ToLowerInvariant();
                }
            }
            catch {}
            return "auto";
        }

        private static void SaveLastExecutedCommandId(string cmdId, bool isSystemAgent)
        {
            try
            {
                if (isSystemAgent || IsAdministrator())
                {
                    if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                    string path = isSystemAgent ? LastSysCommandFilePath : LastCommandFilePath;
                    File.WriteAllText(path, cmdId ?? "");
                }
                else
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\SchoolFilter"))
                    {
                        if (key != null) key.SetValue("LastCommandId", cmdId ?? "", RegistryValueKind.String);
                    }
                }
            }
            catch {}
        }

        private static string ReadLastExecutedCommandId(bool isSystemAgent)
        {
            try
            {
                if (!isSystemAgent && !IsAdministrator())
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\SchoolFilter", false))
                    {
                        if (key != null)
                        {
                            string v = key.GetValue("LastCommandId") as string;
                            if (!string.IsNullOrEmpty(v)) return v.Trim();
                        }
                    }
                }
                string path = isSystemAgent ? LastSysCommandFilePath : LastCommandFilePath;
                if (File.Exists(path))
                {
                    return File.ReadAllText(path).Trim();
                }
            }
            catch {}
            return "";
        }

        private static long GetInstallationTimestampMs()
        {
            try
            {
                string rawTs = GetConfigValue("InstalledAtMs", "");
                long parsed;
                if (!string.IsNullOrEmpty(rawTs) && long.TryParse(rawTs, out parsed) && parsed > 0)
                {
                    return parsed;
                }
                string configPath = Path.Combine(InstallDir, "config.ini");
                if (File.Exists(configPath))
                {
                    DateTime utcWrite = File.GetLastWriteTimeUtc(configPath);
                    return (long)(utcWrite - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                }
            }
            catch {}
            return 0;
        }

        private static bool ShouldExecuteRemoteCommand(string remoteCommand, string remoteCommandId, bool isSystemAgent)
        {
            if (string.IsNullOrEmpty(remoteCommand) || remoteCommand == "none") return false;
            if (remoteCommand != "uninstall" && remoteCommand != "update") return false;
            if (string.IsNullOrEmpty(remoteCommandId) || remoteCommandId == "0") return false;

            if (string.Equals(remoteCommandId, ReadLastExecutedCommandId(isSystemAgent), StringComparison.Ordinal))
            {
                return false;
            }

            long cmdTsMs;
            if (!long.TryParse(remoteCommandId, out cmdTsMs) || cmdTsMs <= 0)
            {
                return false;
            }

            long installTsMs = GetInstallationTimestampMs();
            if (installTsMs > 0 && cmdTsMs <= installTsMs + 3000)
            {
                return false;
            }

            return true;
        }

        private static string GetConfigValue(string keyName, string defaultValue)
        {
            try
            {
                string configPath = Path.Combine(InstallDir, "config.ini");
                if (File.Exists(configPath))
                {
                    string[] lines = File.ReadAllLines(configPath, Encoding.UTF8);
                    foreach (string rawLine in lines)
                    {
                        string line = rawLine.Trim();
                        if (line.StartsWith(";") || line.StartsWith("#") || !line.Contains("="))
                            continue;

                        int idx = line.IndexOf('=');
                        string key = line.Substring(0, idx).Trim();
                        string val = line.Substring(idx + 1).Trim();
                        if (string.Equals(key, keyName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(val))
                        {
                            return val;
                        }
                    }
                }
            }
            catch {}
            return defaultValue;
        }

        private static string GetConfiguredRoomDisplayLabel()
        {
            string room = GetConfigValue("RoomName", "ישיבת נשמת התורה - חדר מחשבים");
            return room;
        }

        private static string GetLocalPacEndpointUrl(long cacheBuster)
        {
            return "http://127.0.0.1:" + ActiveSinkholePort + "/filter.pac?v=" + cacheBuster.ToString();
        }

        private static void EnableFilter()
        {
            EnsureSinkholeRunning();
            long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            RefreshPacSettings(ts);
            ConfigureGameFirewallRules(true);
        }

        private static void NotifyBrowserSettingsChanged()
        {
            try
            {
                try { DnsFlushResolverCache(); } catch {}
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
                IntPtr result;
                SendMessageTimeout(
                    HWND_BROADCAST,
                    WM_SETTINGCHANGE,
                    IntPtr.Zero,
                    "Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings",
                    SMTO_ABORTIFHUNG,
                    500,
                    out result
                );
            }
            catch {}
        }

        private static void RefreshPacSettings(long cacheBuster)
        {
            string pacUrl = GetLocalPacEndpointUrl(cacheBuster);
            SetWinInetPac(true, pacUrl);
            ApplyPacToRegistryRoot(Registry.CurrentUser, true, pacUrl);
            ApplyPacToAllLoadedUsers(true, pacUrl);
            NotifyBrowserSettingsChanged();
        }

        private static string SanitizeDocIdPart(string input)
        {
            if (string.IsNullOrEmpty(input)) return "unknown";
            StringBuilder sb = new StringBuilder();
            foreach (char c in input.Trim())
            {
                if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                }
            }
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        private static string EscapeJsonStr(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");
        }

        private static string GetEffectiveUserName()
        {
            try
            {
                string current = Environment.UserName ?? "";
                if (!WindowsIdentity.GetCurrent().IsSystem &&
                    !string.Equals(current, "SYSTEM", StringComparison.OrdinalIgnoreCase) &&
                    !current.EndsWith("$", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(current))
                {
                    return current;
                }

                string[] subKeyNames = Registry.Users.GetSubKeyNames();
                foreach (string sid in subKeyNames)
                {
                    if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                        !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using (RegistryKey volKey = Registry.Users.OpenSubKey(sid + "\\Volatile Environment", false))
                            {
                                if (volKey != null)
                                {
                                    string u = volKey.GetValue("USERNAME") as string;
                                    if (!string.IsNullOrEmpty(u)) return u;
                                }
                            }
                        }
                        catch {}
                    }
                }
            }
            catch {}
            return Environment.UserName ?? "student";
        }

        private static void ReportComputerHeartbeatToFirestore(bool filterActive)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                string projectId = GetConfigValue("FirebaseProjectId", DefaultFirebaseProjectId);
                string roomId = GetConfigValue("RoomId", DefaultRoomId);
                string roomName = GetConfigValue("RoomName", CurrentRoomDisplayLabel);
                string instName = GetConfigValue("InstitutionName", "ישיבת נשמת התורה");
                string pcName = Environment.MachineName;
                string userName = GetEffectiveUserName();
                string docId = SanitizeDocIdPart(roomId) + "__" + SanitizeDocIdPart(pcName);

                string nowIso = DateTime.UtcNow.ToString("o");
                string rtdbUrl = "https://" + projectId + "-default-rtdb.firebaseio.com/computers/" + Uri.EscapeDataString(docId) + ".json";
                string rtdbJson = "{" +
                    "\"computerName\":\"" + EscapeJsonStr(pcName) + "\"," +
                    "\"userName\":\"" + EscapeJsonStr(userName) + "\"," +
                    "\"roomId\":\"" + EscapeJsonStr(roomId) + "\"," +
                    "\"roomName\":\"" + EscapeJsonStr(roomName) + "\"," +
                    "\"institutionName\":\"" + EscapeJsonStr(instName) + "\"," +
                    "\"version\":\"3.7.2\"," +
                    "\"filterActive\":" + (filterActive ? "true" : "false") + "," +
                    "\"lastSeen\":\"" + nowIso + "\"," +
                    "\"lastSeenMs\":{\".sv\":\"timestamp\"}" +
                "}";

                byte[] bodyBytes = Encoding.UTF8.GetBytes(rtdbJson);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(rtdbUrl);
                req.Method = "PUT";
                req.Proxy = null;
                req.Timeout = 3000;
                req.ContentType = "application/json; charset=utf-8";
                req.ContentLength = bodyBytes.Length;
                using (Stream s = req.GetRequestStream())
                {
                    s.Write(bodyBytes, 0, bodyBytes.Length);
                }
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) {}
            }
            catch {}
        }

        private static void UnregisterComputerFromFirestore()
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                string projectId = GetConfigValue("FirebaseProjectId", DefaultFirebaseProjectId);
                string roomId = GetConfigValue("RoomId", DefaultRoomId);
                string pcName = Environment.MachineName;
                string docId = SanitizeDocIdPart(roomId) + "__" + SanitizeDocIdPart(pcName);

                try
                {
                    string rtdbUrl = "https://" + projectId + "-default-rtdb.firebaseio.com/computers/" + Uri.EscapeDataString(docId) + ".json";
                    HttpWebRequest rtdbReq = (HttpWebRequest)WebRequest.Create(rtdbUrl);
                    rtdbReq.Method = "DELETE";
                    rtdbReq.Proxy = null;
                    rtdbReq.Timeout = 3000;
                    using (HttpWebResponse resp = (HttpWebResponse)rtdbReq.GetResponse()) {}
                }
                catch {}

                string url = "https://firestore.googleapis.com/v1/projects/" + projectId +
                             "/databases/(default)/documents/computers/" + Uri.EscapeDataString(docId);

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "DELETE";
                req.Proxy = null;
                req.Timeout = 3000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) {}
            }
            catch {}
        }

        private static void DisableFilter(bool stopDaemon)
        {
            SetWinInetPac(false, "");
            ApplyPacToRegistryRoot(Registry.CurrentUser, false, "");
            ApplyPacToAllLoadedUsers(false, "");
            ConfigureGameFirewallRules(false);
            EnforceBrowserExtensionPolicies(false, false);

            if (stopDaemon)
            {
                UnregisterComputerFromFirestore();
            }
            else
            {
                ReportComputerHeartbeatToFirestore(false);
            }

            NotifyBrowserSettingsChanged();
        }

        private static void EnsureAppContainerLoopbackExemption()
        {
            if (!IsAdministrator()) return;
            try
            {
                ProcessStartInfo psi1 = new ProcessStartInfo("CheckNetIsolation.exe", "LoopbackExempt -a -n=Microsoft.MicrosoftEdge_8wekyb3d8bbwe")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi1))
                {
                    if (p != null) p.WaitForExit(1000);
                }
                ProcessStartInfo psi2 = new ProcessStartInfo("CheckNetIsolation.exe", "LoopbackExempt -a -n=Microsoft.Win32WebViewHost_cw5n1h2txyewy")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi2))
                {
                    if (p != null) p.WaitForExit(1000);
                }
            }
            catch {}
        }

        private static void ConfigureGameFirewallRules(bool blockGames)
        {
            try
            {
                RunNetsh("advfirewall firewall delete rule name=\"SchoolFilter_BlockGameUDP\"");
                RunNetsh("advfirewall firewall delete rule name=\"SchoolFilter_BlockGameTCP\"");
                RunNetsh("advfirewall firewall delete rule name=\"SchoolFilter_BlockQUIC\"");

                if (blockGames)
                {
                    EnsureAppContainerLoopbackExemption();
                    RunNetsh("advfirewall firewall add rule name=\"SchoolFilter_BlockQUIC\" dir=out action=block protocol=UDP remoteport=443");
                    RunNetsh("advfirewall firewall add rule name=\"SchoolFilter_BlockGameUDP\" dir=out action=block protocol=UDP remoteport=1024-11099,11401-65535");
                    RunNetsh("advfirewall firewall add rule name=\"SchoolFilter_BlockGameTCP\" dir=out action=block protocol=TCP remoteport=1119,3074,3724,5222,6667,7000-9100,19132-19133,25565,27000-27100,30120");
                }
            }
            catch {}
        }

        private static void RunNetsh(string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("netsh.exe", arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(1500);
                }
            }
            catch {}
        }

        private static void EnsureSinkholeRunning()
        {
            try
            {
                string myExePath = Assembly.GetExecutingAssembly().Location;
                int myPid = Process.GetCurrentProcess().Id;
                foreach (Process p in Process.GetProcessesByName("SchoolFilterCtl"))
                {
                    try
                    {
                        if (p.Id == myPid) continue;
                        string otherPath = GetProcessExecutablePath(p);
                        if (!string.IsNullOrEmpty(otherPath) &&
                            !string.Equals(otherPath, myExePath, StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(800);
                        }
                    }
                    catch {}
                }
            }
            catch {}

            if (IsSinkholeRunning())
            {
                return;
            }

            try
            {
                string exePath = Assembly.GetExecutingAssembly().Location;
                ProcessStartInfo psi = new ProcessStartInfo(exePath, "sinkhole")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);

                for (int i = 0; i < 10; i++)
                {
                    Thread.Sleep(50);
                    if (IsSinkholeRunning())
                    {
                        break;
                    }
                }
            }
            catch {}
        }

        private static bool IsSafePacDomainPattern(string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern.Length > 120) return false;
            foreach (char c in pattern)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '*'))
                {
                    return false;
                }
            }
            return true;
        }

        private static string LoadInitialPacScript()
        {
            bool shouldBeEnabled = (ReadLocalOverride() != "allow");
            try
            {
                if (File.Exists(CachedPacFilePath))
                {
                    string cached = File.ReadAllText(CachedPacFilePath, Encoding.ASCII);
                    if (!string.IsNullOrEmpty(cached))
                    {
                        if (shouldBeEnabled && cached.Contains("var FILTER_ENABLED = false;"))
                        {
                            cached = cached.Replace("var FILTER_ENABLED = false;", "var FILTER_ENABLED = true;");
                        }
                        return cached;
                    }
                }
                string installedPac = Path.Combine(InstallDir, "filter.pac");
                if (File.Exists(installedPac))
                {
                    return File.ReadAllText(installedPac, Encoding.ASCII);
                }
            }
            catch {}

            return GenerateDynamicPacScript(shouldBeEnabled, true, new List<string>
            {
                "one-class.co.il", "*.one-class.co.il",
                "gemini.google.com", "*.gemini.google.com",
                "copilot.microsoft.com", "*.copilot.microsoft.com",
                "edu.gov.il", "*.edu.gov.il",
                "education.gov.il", "*.education.gov.il",
                "classroom.google.com", "docs.google.com", "drive.google.com", "accounts.google.com"
            });
        }

        private static string GenerateDynamicPacScript(bool filterEnabled, bool blockLocalCode, List<string> userWhitelist)
        {
            List<string> effectiveList = new List<string>(userWhitelist);

            // Only allow the web portal & Firebase/Firestore API for teacher management (no raw.githubusercontent.com in browser!)
            string[] coreInfraDomains = new string[]
            {
                "sefitrailer.github.io",
                "school-filter-2026.web.app",
                "school-filter-2026.firebaseapp.com",
                "firestore.googleapis.com",
                "*.firebaseio.com", "*.firebasedatabase.app"
            };
            foreach (string infra in coreInfraDomains)
            {
                if (!effectiveList.Contains(infra)) effectiveList.Add(infra);
            }

            // 1. Google Suite & Authentication Helper Expansion (Gemini, Classroom, Docs, Drive, Accounts, etc.)
            bool hasGoogle = effectiveList.Exists(d => {
                string s = (d ?? "").ToLowerInvariant();
                return s.Contains("google.com") || s.Contains("gemini") || s.Contains("classroom");
            });
            if (hasGoogle)
            {
                string[] googleHelpers = new string[]
                {
                    "accounts.google.com", "*.accounts.google.com",
                    "myaccount.google.com", "*.myaccount.google.com",
                    "accounts.youtube.com",
                    "gemini.google.com", "*.gemini.google.com",
                    "bard.google.com", "*.bard.google.com",
                    "classroom.google.com", "*.classroom.google.com",
                    "docs.google.com", "*.docs.google.com",
                    "drive.google.com", "*.drive.google.com",
                    "sheets.google.com", "*.sheets.google.com",
                    "slides.google.com", "*.slides.google.com",
                    "forms.google.com", "*.forms.google.com",
                    "apis.google.com",
                    "*.googleapis.com", "googleapis.com",
                    "*.gstatic.com", "gstatic.com",
                    "*.googleusercontent.com", "googleusercontent.com",
                    "*.clients6.google.com", "clients6.google.com",
                    "clients1.google.com", "clients2.google.com", "clients3.google.com", "clients4.google.com", "clients5.google.com",
                    "play.google.com", "play.googleapis.com",
                    "passkeys.google.com", "fido.google.com",
                    "csp.withgoogle.com",
                    "recaptcha.net", "*.recaptcha.net", "www.recaptcha.net",
                    "lh3.google.com", "ogs.google.com"
                };
                foreach (string h in googleHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            // 2. Microsoft Copilot & Education Authentication Helper Expansion
            bool hasCopilot = effectiveList.Exists(d => (d ?? "").IndexOf("copilot", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasCopilot)
            {
                string[] copilotHelpers = new string[]
                {
                    "copilot.microsoft.com", "*.copilot.microsoft.com",
                    "copilot.cloud.microsoft", "*.cloud.microsoft",
                    "sydney.bing.com", "edgeservices.bing.com", "*.bing.net",
                    "login.live.com", "login.microsoftonline.com", "account.microsoft.com",
                    "*.msauth.net", "*.msftauth.net", "auth.gfx.ms", "aadcdn.msauth.net",
                    "msedge.api.cdp.microsoft.com", "config.edge.skype.com",
                    "challenges.cloudflare.com",
                    "assets.msn.com", "ai.microsoftol.com", "fpt.dfp.microsoft.com"
                };
                foreach (string h in copilotHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            // 3. Ministry of Education (EduLogin & Government SSO) Helper Expansion
            bool hasEdu = effectiveList.Exists(d => {
                string s = (d ?? "").ToLowerInvariant();
                return s.Contains("edu.gov.il") || s.Contains("education.gov.il");
            });
            if (hasEdu)
            {
                string[] eduHelpers = new string[]
                {
                    "edu.gov.il", "*.edu.gov.il",
                    "education.gov.il", "*.education.gov.il",
                    "gov.il", "*.gov.il",
                    "cet.ac.il", "*.cet.ac.il"
                };
                foreach (string h in eduHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            // 4. One-Class School System Helper Expansion
            bool hasOneClass = effectiveList.Exists(d => (d ?? "").IndexOf("one-class.co.il", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasOneClass)
            {
                string[] oneClassHelpers = new string[]
                {
                    "*.supabase.co", "supabase.co",
                    "*.supabase.in", "supabase.in",
                    "*.r2.dev",
                    "fonts.googleapis.com", "fonts.gstatic.com",
                    "accounts.google.com", "*.accounts.google.com",
                    "myaccount.google.com", "*.myaccount.google.com",
                    "accounts.youtube.com",
                    "apis.google.com", "*.googleapis.com", "googleapis.com",
                    "ssl.gstatic.com", "www.gstatic.com", "*.gstatic.com", "gstatic.com",
                    "*.googleusercontent.com", "googleusercontent.com",
                    "play.google.com", "play.googleapis.com",
                    "passkeys.google.com", "fido.google.com", "csp.withgoogle.com",
                    "recaptcha.net", "*.recaptcha.net", "www.recaptcha.net",
                    "connector-gateway.lovable.dev", "api.elevenlabs.io",
                    "challenges.cloudflare.com",
                    "edu.gov.il", "*.edu.gov.il",
                    "education.gov.il", "*.education.gov.il",
                    "gov.il", "*.gov.il",
                    "cet.ac.il", "*.cet.ac.il",
                    "mashov.info", "*.mashov.info"
                };
                foreach (string h in oneClassHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            // 5. Wikipedia Helper Expansion
            bool hasWikipedia = effectiveList.Exists(d => (d ?? "").IndexOf("wikipedia.org", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasWikipedia)
            {
                string[] wikiHelpers = new string[]
                {
                    "wikimedia.org", "*.wikimedia.org", "upload.wikimedia.org"
                };
                foreach (string h in wikiHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            // 6. Canva Helper Expansion
            bool hasCanva = effectiveList.Exists(d => (d ?? "").IndexOf("canva.com", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasCanva)
            {
                string[] canvaHelpers = new string[]
                {
                    "canva-assets.com", "*.canva-assets.com"
                };
                foreach (string h in canvaHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            // 7. Kahoot Helper Expansion
            bool hasKahoot = effectiveList.Exists(d => (d ?? "").IndexOf("kahoot", StringComparison.OrdinalIgnoreCase) >= 0);
            if (hasKahoot)
            {
                string[] kahootHelpers = new string[]
                {
                    "kahoot.it", "*.kahoot.it", "kahoot.com", "*.kahoot.com"
                };
                foreach (string h in kahootHelpers)
                {
                    if (!effectiveList.Contains(h)) effectiveList.Add(h);
                }
            }

            List<string> sanitizedList = new List<string>();
            foreach (string rawItem in effectiveList)
            {
                string cleanItem = (rawItem ?? "").Trim().ToLowerInvariant();
                if (IsSafePacDomainPattern(cleanItem) && !sanitizedList.Contains(cleanItem))
                {
                    sanitizedList.Add(cleanItem);
                }
            }
            CurrentEffectivePacWhitelist = new List<string>(sanitizedList);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("function FindProxyForURL(url, host) {");
            sb.AppendLine("    host = host.toLowerCase();");
            sb.AppendLine("    var FILTER_ENABLED = " + (filterEnabled ? "true" : "false") + ";");
            sb.AppendLine("    var BLOCK_LOCAL_CODE = " + (blockLocalCode ? "true" : "false") + ";");
            sb.AppendLine("    if (!FILTER_ENABLED) { return \"DIRECT\"; }");
            sb.AppendLine("    if ((host === \"www.google.com\" || host === \"google.com\") && url.indexOf(\"/recaptcha\") >= 0) { return \"DIRECT\"; }");
            sb.AppendLine("    function hasExactPort(u, h, p) {");
            sb.AppendLine("        var schemeEnd = u.indexOf(\"://\");");
            sb.AppendLine("        if (schemeEnd < 0) return false;");
            sb.AppendLine("        var prefix = h + \":\" + p;");
            sb.AppendLine("        if (u.substring(schemeEnd + 3, schemeEnd + 3 + prefix.length) !== prefix) return false;");
            sb.AppendLine("        var after = u.charAt(schemeEnd + 3 + prefix.length);");
            sb.AppendLine("        return after === \"\" || after === \"/\" || after === \"?\" || after === \"#\";");
            sb.AppendLine("    }");
            sb.AppendLine("    var isLocalOrLan = (isPlainHostName(host) || shExpMatch(host, \"*.local\") || shExpMatch(host, \"localhost\") || shExpMatch(host, \"127.*\") || host === \"0.0.0.0\" || host === \"::1\" || host === \"[::1]\" || shExpMatch(host, \"10.*\") || shExpMatch(host, \"192.168.*\") || shExpMatch(host, \"172.16.*\") || shExpMatch(host, \"172.17.*\") || shExpMatch(host, \"172.18.*\") || shExpMatch(host, \"172.19.*\") || shExpMatch(host, \"172.2*.*\") || shExpMatch(host, \"172.30.*\") || shExpMatch(host, \"172.31.*\"));");
            sb.AppendLine("    if (isLocalOrLan) {");
            sb.AppendLine("        var lowerUrl = url.toLowerCase();");
            sb.AppendLine("        if ((host === \"127.0.0.1\" || host === \"localhost\") && (hasExactPort(lowerUrl, host, \"9999\") || hasExactPort(lowerUrl, host, \"9998\"))) {");
            sb.AppendLine("            return \"DIRECT\";");
            sb.AppendLine("        }");
            sb.AppendLine("        if (hasExactPort(lowerUrl, host, \"11100\") || hasExactPort(lowerUrl, host, \"11400\")) {");
            sb.AppendLine("            return \"DIRECT\";");
            sb.AppendLine("        }");
            sb.AppendLine("        if (!BLOCK_LOCAL_CODE) {");
            sb.AppendLine("            return \"DIRECT\";");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    var whitelist = [");
            for (int i = 0; i < sanitizedList.Count; i++)
            {
                string item = sanitizedList[i];
                string comma = (i < sanitizedList.Count - 1) ? "," : "";
                sb.AppendLine("        \"" + item + "\"" + comma);
            }
            sb.AppendLine("    ];");
            sb.AppendLine("    for (var i = 0; i < whitelist.length; i++) {");
            sb.AppendLine("        var pattern = whitelist[i].toLowerCase();");
            sb.AppendLine("        if (shExpMatch(host, pattern)) { return \"DIRECT\"; }");
            sb.AppendLine("        if (pattern.indexOf(\"*.\") === 0) {");
            sb.AppendLine("            var baseDomain = pattern.substring(2);");
            sb.AppendLine("            if (host === baseDomain) { return \"DIRECT\"; }");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    return \"PROXY 127.0.0.1:" + ActiveSinkholePort + "\";");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static bool IsTechnicalHelperDomain(string clean)
        {
            if (string.IsNullOrEmpty(clean)) return true;
            if (clean.StartsWith("accounts.") || clean.StartsWith("myaccount.") || clean.StartsWith("oauth.")) return true;
            if (clean.EndsWith(".googleapis.com") || clean == "googleapis.com") return true;
            if (clean.EndsWith(".gstatic.com") || clean == "gstatic.com") return true;
            if (clean.EndsWith(".googleusercontent.com") || clean == "googleusercontent.com") return true;
            if (clean.EndsWith(".supabase.co") || clean == "supabase.co") return true;
            if (clean.EndsWith(".supabase.in") || clean == "supabase.in") return true;
            if (clean.EndsWith(".r2.dev") || clean == "r2.dev") return true;
            if (clean.EndsWith(".msauth.net") || clean == "msauth.net") return true;
            if (clean.EndsWith(".msftauth.net") || clean == "msftauth.net") return true;
            if (clean.EndsWith(".bing.net") || clean == "bing.net") return true;
            if (clean.EndsWith(".wikimedia.org") || clean == "wikimedia.org") return true;
            if (clean.EndsWith(".canva-assets.com") || clean == "canva-assets.com") return true;
            if (clean == "apis.google.com" || clean == "play.google.com" || clean == "play.googleapis.com" ||
                clean == "passkeys.google.com" || clean == "fido.google.com" || clean == "csp.withgoogle.com" ||
                clean == "lh3.google.com" || clean == "ogs.google.com" || clean == "recaptcha.net" ||
                clean == "challenges.cloudflare.com" || clean == "connector-gateway.lovable.dev" ||
                clean == "api.elevenlabs.io" || clean == "auth.gfx.ms" || clean == "aadcdn.msauth.net" ||
                clean == "assets.msn.com" || clean == "ai.microsoftol.com" || clean == "fpt.dfp.microsoft.com" ||
                clean == "config.edge.skype.com" || clean == "sydney.bing.com" || clean == "edgeservices.bing.com" ||
                clean == "accounts.youtube.com" || clean == "clients6.google.com" || clean == "clients1.google.com" ||
                clean == "clients2.google.com" || clean == "clients3.google.com" || clean == "clients4.google.com" ||
                clean == "clients5.google.com" || clean == "copilot.cloud.microsoft" || clean == "cloud.microsoft" ||
                clean == "bard.google.com")
            {
                return true;
            }
            return false;
        }

        private static List<string> ExtractCleanBaseDomains(List<string> rawWhitelist)
        {
            List<string> baseDomains = new List<string>();
            if (rawWhitelist == null) return baseDomains;
            foreach (string item in rawWhitelist)
            {
                string clean = item.Trim().ToLowerInvariant();
                if (clean.StartsWith("*.")) clean = clean.Substring(2);
                if (string.IsNullOrEmpty(clean) || IsTechnicalHelperDomain(clean) || !IsSafePacDomainPattern(clean)) continue;
                if (!baseDomains.Contains(clean))
                {
                    baseDomains.Add(clean);
                }
            }
            return baseDomains;
        }

        private static string FetchCloudRoomJson(string projectId, string roomId, string userAgent)
        {
            string rtdbUrl = "https://" + projectId + "-default-rtdb.firebaseio.com/rooms/" + Uri.EscapeDataString(roomId) + ".json";
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(rtdbUrl);
                req.Proxy = null;
                req.Timeout = 3500;
                req.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
                req.Headers[HttpRequestHeader.CacheControl] = "no-cache, no-store, must-revalidate";
                req.Headers[HttpRequestHeader.Pragma] = "no-cache";
                req.UserAgent = userAgent;

                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    string json = sr.ReadToEnd();
                    if (!string.IsNullOrEmpty(json) && json.Trim() != "null")
                    {
                        return json;
                    }
                }
            }
            catch {}

            string firestoreUrl = "https://firestore.googleapis.com/v1/projects/" + projectId +
                                  "/databases/(default)/documents/rooms/" + Uri.EscapeDataString(roomId);
            HttpWebRequest fsReq = (HttpWebRequest)WebRequest.Create(firestoreUrl);
            fsReq.Proxy = null;
            fsReq.Timeout = 3500;
            fsReq.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            fsReq.Headers[HttpRequestHeader.CacheControl] = "no-cache, no-store, must-revalidate";
            fsReq.Headers[HttpRequestHeader.Pragma] = "no-cache";
            fsReq.UserAgent = userAgent;

            using (HttpWebResponse fsResp = (HttpWebResponse)fsReq.GetResponse())
            using (StreamReader fsSr = new StreamReader(fsResp.GetResponseStream(), Encoding.UTF8))
            {
                return fsSr.ReadToEnd();
            }
        }

        private static bool ParseFirestoreRoomJson(
            string json,
            out bool filterEnabled,
            out bool blockLocalCode,
            out List<string> whitelist,
            out string roomLabel,
            out string updatedAt,
            out string remoteCommand,
            out string remoteCommandId)
        {
            filterEnabled = true;
            blockLocalCode = true;
            whitelist = new List<string>();
            roomLabel = GetConfiguredRoomDisplayLabel();
            updatedAt = "";
            remoteCommand = "none";
            remoteCommandId = "0";

            if (string.IsNullOrEmpty(json) || json.Trim() == "null") return false;

            try
            {
                // Support both clean RTDB JSON ("filterEnabled":true) and Firestore JSON ("filterEnabled":{"booleanValue":true})
                Match boolMatch = Regex.Match(json, "\"filterEnabled\"\\s*:\\s*(?:\\{\\s*\"booleanValue\"\\s*:\\s*)?(true|false)", RegexOptions.IgnoreCase);
                if (boolMatch.Success)
                {
                    filterEnabled = string.Equals(boolMatch.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
                }

                // Per-room option to block local HTML/code execution (defaults to true when locked)
                Match localCodeMatch = Regex.Match(json, "\"blockLocalCode\"\\s*:\\s*(?:\\{\\s*\"booleanValue\"\\s*:\\s*)?(true|false)", RegexOptions.IgnoreCase);
                if (localCodeMatch.Success)
                {
                    blockLocalCode = string.Equals(localCodeMatch.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
                }

                // Support per-computer lock/unlock override ("computerOverrides": { "NISHMAS05": "open" | "locked" })
                string myPc = (Environment.MachineName ?? "").Trim();
                if (!string.IsNullOrEmpty(myPc))
                {
                    int ovIdx = json.IndexOf("\"computerOverrides\"", StringComparison.OrdinalIgnoreCase);
                    if (ovIdx >= 0)
                    {
                        string afterOv = json.Substring(ovIdx);
                        Match pcOvMatch = Regex.Match(
                            afterOv,
                            "\"" + Regex.Escape(myPc) + "\"\\s*:\\s*(?:\\{\\s*\"stringValue\"\\s*:\\s*)?\"(open|locked|allow|block)\"",
                            RegexOptions.IgnoreCase
                        );
                        if (pcOvMatch.Success)
                        {
                            string ovMode = pcOvMatch.Groups[1].Value.ToLowerInvariant();
                            if (ovMode == "open" || ovMode == "allow")
                            {
                                filterEnabled = false;
                            }
                            else if (ovMode == "locked" || ovMode == "block")
                            {
                                filterEnabled = true;
                            }
                        }
                    }
                }

                Match rMatch = Regex.Match(json, "\"name\"\\s*:\\s*(?:\\{\\s*\"stringValue\"\\s*:\\s*)?\"([^\"]+)\"");
                if (rMatch.Success && !string.IsNullOrEmpty(rMatch.Groups[1].Value) && !rMatch.Groups[1].Value.StartsWith("projects/"))
                {
                    roomLabel = rMatch.Groups[1].Value;
                }

                Match uMatch = Regex.Match(json, "\"updatedAt\"\\s*:\\s*(?:\\{\\s*\"stringValue\"\\s*:\\s*)?\"([^\"]+)\"");
                if (uMatch.Success)
                {
                    updatedAt = uMatch.Groups[1].Value;
                }

                Match cmdMatch = Regex.Match(json, "\"remoteCommand\"\\s*:\\s*(?:\\{\\s*\"stringValue\"\\s*:\\s*)?\"([^\"]+)\"");
                if (cmdMatch.Success)
                {
                    remoteCommand = cmdMatch.Groups[1].Value.Trim().ToLowerInvariant();
                }

                Match cmdIdMatch = Regex.Match(json, "\"remoteCommandId\"\\s*:\\s*(?:\\{\\s*\"stringValue\"\\s*:\\s*)?\"([^\"]+)\"");
                if (cmdIdMatch.Success)
                {
                    remoteCommandId = cmdIdMatch.Groups[1].Value.Trim();
                }

                int wlIdx = json.IndexOf("\"whitelist\"", StringComparison.OrdinalIgnoreCase);
                if (wlIdx >= 0)
                {
                    int arrStart = json.IndexOf("[", wlIdx);
                    int arrEnd = (arrStart >= 0) ? json.IndexOf("]", arrStart) : -1;
                    if (arrStart >= 0 && arrEnd > arrStart)
                    {
                        string wlSection = json.Substring(arrStart + 1, arrEnd - arrStart - 1);
                        MatchCollection fsMatches = Regex.Matches(wlSection, "\"stringValue\"\\s*:\\s*\"([^\"]+)\"");
                        if (fsMatches.Count > 0)
                        {
                            foreach (Match m in fsMatches)
                            {
                                string domain = m.Groups[1].Value.Trim().ToLowerInvariant();
                                if (!string.IsNullOrEmpty(domain))
                                {
                                    string baseDom = domain.StartsWith("*.") ? domain.Substring(2) : domain;
                                    if (IsSafePacDomainPattern(baseDom))
                                    {
                                        if (!whitelist.Contains(baseDom)) whitelist.Add(baseDom);
                                        if (!whitelist.Contains("*." + baseDom)) whitelist.Add("*." + baseDom);
                                    }
                                }
                            }
                        }
                        else
                        {
                            MatchCollection rtdbMatches = Regex.Matches(wlSection, "\"([^\"]+)\"");
                            foreach (Match m in rtdbMatches)
                            {
                                string domain = m.Groups[1].Value.Trim().ToLowerInvariant();
                                if (!string.IsNullOrEmpty(domain))
                                {
                                    string baseDom = domain.StartsWith("*.") ? domain.Substring(2) : domain;
                                    if (IsSafePacDomainPattern(baseDom))
                                    {
                                        if (!whitelist.Contains(baseDom)) whitelist.Add(baseDom);
                                        if (!whitelist.Contains("*." + baseDom)) whitelist.Add("*." + baseDom);
                                    }
                                }
                            }
                        }
                    }
                }

                if (whitelist.Count == 0)
                {
                    whitelist.AddRange(new string[]
                    {
                        "one-class.co.il", "*.one-class.co.il",
                        "gemini.google.com", "*.gemini.google.com",
                        "copilot.microsoft.com", "*.copilot.microsoft.com",
                        "edu.gov.il", "*.edu.gov.il",
                        "classroom.google.com"
                    });
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void ExecuteRemoteUninstall()
        {
            if (!IsAdministrator()) return;

            try
            {
                Environment.CurrentDirectory = Path.GetTempPath();
            }
            catch {}

            // 1. Immediately restore direct internet and remove firewall rules
            DisableFilter(false);
            UnregisterComputerFromFirestore();

            // 2. Clean up startup registry, scheduled tasks, browser policies, shortcuts, and Uninstall key
            try
            {
                using (RegistryKey runKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (runKey != null) runKey.DeleteValue("SchoolFilter", false);
                }
            }
            catch {}

            try
            {
                using (RegistryKey cuRunKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (cuRunKey != null) cuRunKey.DeleteValue("SchoolFilter", false);
                }
            }
            catch {}

            try
            {
                foreach (string taskName in new string[] { "SchoolFilterSystemAgent", "SchoolFilterGuard", "SchoolFilterRemoteUninstall", "SchoolFilterRemoteUpdate", "SchoolFilterElevatedExec", "SchoolFilterBootstrapAdmin" })
                {
                    ProcessStartInfo stPsi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + taskName + "\" /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process p = Process.Start(stPsi))
                    {
                        if (p != null) p.WaitForExit(1500);
                    }
                }
            }
            catch {}

            string[] policyPaths = new string[]
            {
                @"SOFTWARE\Policies\Google\Chrome",
                @"SOFTWARE\Policies\Microsoft\Edge",
                @"SOFTWARE\Policies\BraveSoftware\Brave"
            };
            foreach (string path in policyPaths)
            {
                try
                {
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(path, true))
                    {
                        if (key != null)
                        {
                            key.DeleteValue("ProxyMode", false);
                            key.DeleteValue("ProxyPacUrl", false);
                            key.DeleteValue("QuicAllowed", false);
                            key.DeleteValue("DnsOverHttpsMode", false);
                            key.DeleteValue("AllowDinosaurEasterEgg", false);
                            key.DeleteValue("AllowSurfGame", false);
                            key.DeleteValue("BlockExternalExtensions", false);
                            key.DeleteValue("DeveloperToolsAvailability", false);
                            key.DeleteValue("ExtensionSettings", false);
                            key.DeleteSubKeyTree("ExtensionInstallBlocklist", false);
                            key.DeleteSubKeyTree("ExtensionInstallAllowlist", false);
                            key.DeleteSubKeyTree("URLBlocklist", false);
                            key.DeleteSubKeyTree("URLAllowlist", false);
                            key.DeleteSubKeyTree("JavaScriptBlockedForUrls", false);
                        }
                    }
                }
                catch {}
            }
            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Policies\Mozilla\Firefox", false);
            }
            catch {}

            try
            {
                using (RegistryKey storeKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\WindowsStore", true))
                {
                    if (storeKey != null)
                    {
                        storeKey.DeleteValue("RemoveWindowsStore", false);
                        storeKey.DeleteValue("AutoDownload", false);
                        storeKey.DeleteValue("RequirePrivateStoreOnly", false);
                    }
                }
            }
            catch {}

            try
            {
                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "SchoolFilter - ממשק ניהול למורה.url");
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

                string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "SchoolFilter");
                if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, true);
            }
            catch {}

            try
            {
                Registry.LocalMachine.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SchoolFilter", false);
            }
            catch {}
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SchoolFilter", false);
            }
            catch {}

            // 3. Spawn detached cleanup batch script from protected Windows\Temp directory
            try
            {
                string sysTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
                if (!Directory.Exists(sysTemp)) sysTemp = Path.GetTempPath();
                string batchCleanup = Path.Combine(sysTemp, "SchoolFilter_RemoteUninstall_" + Guid.NewGuid().ToString("N") + ".bat");
                string cleanupScript = string.Format(
                    "@echo off\r\n" +
                    "cd /d \"{2}\"\r\n" +
                    "ping 127.0.0.1 -n 2 > nul\r\n" +
                    "taskkill /F /IM SchoolFilterCtl.exe >nul 2>&1\r\n" +
                    "schtasks /Delete /TN \"SchoolFilterSystemAgent\" /F >nul 2>&1\r\n" +
                    "schtasks /Delete /TN \"SchoolFilterRemoteUninstall\" /F >nul 2>&1\r\n" +
                    "schtasks /Delete /TN \"SchoolFilterRemoteUpdate\" /F >nul 2>&1\r\n" +
                    "schtasks /Delete /TN \"SchoolFilterElevatedExec\" /F >nul 2>&1\r\n" +
                    "icacls \"{0}\" /reset /T /C /Q >nul 2>&1\r\n" +
                    "icacls \"{1}\" /reset /T /C /Q >nul 2>&1\r\n" +
                    "for /L %%i in (1,1,15) do (\r\n" +
                    "    if exist \"{0}\" (\r\n" +
                    "        rmdir /S /Q \"{0}\" >nul 2>&1\r\n" +
                    "        if exist \"{0}\" ping 127.0.0.1 -n 2 > nul\r\n" +
                    "    )\r\n" +
                    ")\r\n" +
                    "if exist \"{1}\" rmdir /S /Q \"{1}\" >nul 2>&1\r\n" +
                    "del \"%~f0\" >nul 2>&1\r\n",
                    InstallDir,
                    DataDir,
                    sysTemp
                );
                File.WriteAllText(batchCleanup, cleanupScript);

                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + batchCleanup + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = sysTemp
                };
                Process.Start(psi);
            }
            catch {}
        }

        private static string ComputeFileSha256Hex(string filePath)
        {
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private static bool VerifyDownloadedInstaller(string filePath, string sourceUrl)
        {
            try
            {
                FileInfo fi = new FileInfo(filePath);
                if (!fi.Exists || fi.Length < 40000 || fi.Length > 25 * 1024 * 1024)
                {
                    return false;
                }

                // 1. If a companion .sha256 digest file is published on the HTTPS server, strictly enforce hash match
                try
                {
                    string shaUrl = sourceUrl + ".sha256?t=" + DateTime.UtcNow.Ticks;
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(shaUrl);
                    req.Proxy = null;
                    req.Timeout = 5000;
                    req.UserAgent = "SchoolFilter-Updater/3.7.2";
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string rawHashText = (sr.ReadToEnd() ?? "").Trim();
                        string expectedHash = rawHashText.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim().ToLowerInvariant();
                        if (expectedHash.Length == 64 && Regex.IsMatch(expectedHash, "^[0-9a-f]{64}$"))
                        {
                            string actualHash = ComputeFileSha256Hex(filePath).ToLowerInvariant();
                            if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                            {
                                return false;
                            }
                        }
                    }
                }
                catch
                {
                    // If .sha256 companion file is not yet published on the static host, fall through to strict binary structure verification
                }

                // 2. Verify PE header & .NET Assembly structure without executing any code (prevents third-party binaries)
                byte[] rawBytes = File.ReadAllBytes(filePath);
                if (rawBytes.Length < 40000 || rawBytes[0] != (byte)'M' || rawBytes[1] != (byte)'Z')
                {
                    return false;
                }

                Assembly asm = Assembly.ReflectionOnlyLoad(rawBytes);
                if (asm == null) return false;

                Type setupType = asm.GetType("SchoolFilter.Setup.Program", false, false);
                if (setupType == null) return false;

                string[] resources = asm.GetManifestResourceNames();
                bool hasCtlResource = false;
                bool hasPacResource = false;
                if (resources != null)
                {
                    foreach (string res in resources)
                    {
                        if (string.Equals(res, "SchoolFilterCtl.exe", StringComparison.OrdinalIgnoreCase)) hasCtlResource = true;
                        if (string.Equals(res, "filter.pac", StringComparison.OrdinalIgnoreCase)) hasPacResource = true;
                    }
                }

                return hasCtlResource && hasPacResource;
            }
            catch
            {
                return false;
            }
        }

        private static readonly string[] OfficialUpdateUrls = new string[]
        {
            "https://school-filter-2026.web.app/dist/SchoolFilter_Setup.exe",
            "https://sefitrailer.github.io/SchoolFilter/dist/SchoolFilter_Setup.exe",
            "https://raw.githubusercontent.com/SefiTrailer/SchoolFilter/main/dist/SchoolFilter_Setup.exe"
        };

        private static string FetchRemoteInstallerSha256()
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                foreach (string url in OfficialUpdateUrls)
                {
                    try
                    {
                        string shaUrl = url + ".sha256?t=" + DateTime.UtcNow.Ticks;
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(shaUrl);
                        req.Proxy = null;
                        req.Timeout = 5000;
                        req.UserAgent = "SchoolFilter-Updater/3.7.2";
                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                        {
                            string rawHashText = (sr.ReadToEnd() ?? "").Trim();
                            string[] parts = rawHashText.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length > 0)
                            {
                                string expectedHash = parts[0].Trim().ToLowerInvariant();
                                if (expectedHash.Length == 64 && Regex.IsMatch(expectedHash, "^[0-9a-f]{64}$"))
                                {
                                    return expectedHash;
                                }
                            }
                        }
                    }
                    catch {}
                }
            }
            catch {}
            return null;
        }

        private static bool IsInstalledBinaryMatchingHash(string installedFilePath, string remoteExpectedSha256)
        {
            if (string.IsNullOrEmpty(installedFilePath) || string.IsNullOrEmpty(remoteExpectedSha256))
            {
                return false;
            }
            string cleanExpected = remoteExpectedSha256.Trim().ToLowerInvariant();
            if (cleanExpected.Length != 64 || !Regex.IsMatch(cleanExpected, "^[0-9a-f]{64}$"))
            {
                return false;
            }
            try
            {
                if (!File.Exists(installedFilePath)) return false;
                string localHash = ComputeFileSha256Hex(installedFilePath).ToLowerInvariant();
                return string.Equals(localHash, cleanExpected, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsLocalInstallationAlreadyUpToDate()
        {
            try
            {
                string installedSetupCopy = Path.Combine(InstallDir, "Uninstall.exe");
                if (!File.Exists(installedSetupCopy)) return false;
                string remoteHash = FetchRemoteInstallerSha256();
                if (string.IsNullOrEmpty(remoteHash)) return false;
                return IsInstalledBinaryMatchingHash(installedSetupCopy, remoteHash);
            }
            catch
            {
                return false;
            }
        }

        private static bool ExecuteRemoteUpdate()
        {
            // Security hardening: only SYSTEM / Administrator may download and execute an update
            if (!IsAdministrator())
            {
                return false;
            }

            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                ServicePointManager.ServerCertificateValidationCallback = null;

                // Skip redundant download & reinstall if local Uninstall.exe already matches the cloud installer SHA256
                if (IsLocalInstallationAlreadyUpToDate())
                {
                    return false;
                }

                LockDataDirectoryPermissions();
                string securePayloadPath = Path.Combine(DataDir, "remote_update_setup.exe");
                bool downloadedAndVerified = false;

                foreach (string url in OfficialUpdateUrls)
                {
                    try
                    {
                        if (File.Exists(securePayloadPath))
                        {
                            File.SetAttributes(securePayloadPath, FileAttributes.Normal);
                            File.Delete(securePayloadPath);
                        }

                        string bustUrl = url + "?t=" + DateTime.UtcNow.Ticks;
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(bustUrl);
                        req.Proxy = null;
                        req.Timeout = 15000;
                        req.UserAgent = "SchoolFilter-Updater/3.7.2";
                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        using (Stream s = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(securePayloadPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            s.CopyTo(fs);
                        }

                        if (VerifyDownloadedInstaller(securePayloadPath, url))
                        {
                            downloadedAndVerified = true;
                            break;
                        }
                        else
                        {
                            try { File.Delete(securePayloadPath); } catch {}
                        }
                    }
                    catch {}
                }

                if (!downloadedAndVerified || !File.Exists(securePayloadPath))
                {
                    return false;
                }

                LockDataDirectoryPermissions();

                string roomId = SanitizeDocIdPart(GetConfigValue("RoomId", DefaultRoomId));
                string defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SchoolFilter");
                string dirArg = string.Equals(InstallDir, defaultDir, StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : " \"/DIR=" + InstallDir + "\"";
                string setupArgs = "/STUDENT /ROOM=" + roomId + dirArg + " /VERYSILENT /SUPPRESSMSGBOXES";

                // Execute the verified installer directly from the SYSTEM-locked directory
                ProcessStartInfo psi = new ProcessStartInfo(securePayloadPath, setupArgs)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = DataDir
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void SpawnDelayedUserSessionRestart()
        {
            try
            {
                string ctlPath = Path.Combine(InstallDir, "SchoolFilterCtl.exe");
                if (!File.Exists(ctlPath)) return;
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 8 > nul & \"" + ctlPath + "\" watchdog")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = InstallDir
                };
                Process.Start(psi);
            }
            catch {}
        }

        // Background daemon running as NT AUTHORITY\SYSTEM (via Scheduled Task SchoolFilterSystemAgent)
        // Ensures Remote Update, Remote Uninstall, Registry PAC sync, and Windows Firewall rules execute with full Administrator privileges
        // even when the logged-in user is a standard Student account without Admin permissions.
        private static void RunSystemAgentDaemon()
        {
            if (!IsAdministrator()) return;

            bool createdNew;
            using (Mutex mutex = CreateScopedMutex(SystemAgentMutexName, out createdNew, true))
            {
                if (mutex == null || !createdNew)
                {
                    return;
                }

                // If no _v350 sinkhole is running yet, any other SchoolFilterCtl process is a legacy process holding port 9999; terminate it
                if (!IsSinkholeRunning())
                {
                    try
                    {
                        int myPid = Process.GetCurrentProcess().Id;
                        foreach (Process p in Process.GetProcessesByName("SchoolFilterCtl"))
                        {
                            try
                            {
                                if (p.Id != myPid)
                                {
                                    p.Kill();
                                    p.WaitForExit(1000);
                                }
                            }
                            catch {}
                        }
                    }
                    catch {}
                }

                // Ensure ProgramData\SchoolFilter is strictly locked to SYSTEM & Administrators only
                LockDataDirectoryPermissions();

                // Add Windows Defender exclusions so SchoolFilter is never falsely flagged
                try
                {
                    ProcessStartInfo mpPsi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"try { Add-MpPreference -ExclusionPath '" + InstallDir + "','" + DataDir + "' -ExclusionProcess 'SchoolFilterCtl.exe','SchoolFilter_Setup.exe' -ErrorAction SilentlyContinue } catch {}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process p = Process.Start(mpPsi))
                    {
                        if (p != null) p.WaitForExit(3000);
                    }
                }
                catch {}

                // Clean up any legacy insecure scheduled tasks or trigger files from older versions
                try
                {
                    string legacyTrigger = Path.Combine(DataDir, "trigger_update.txt");
                    if (File.Exists(legacyTrigger)) File.Delete(legacyTrigger);
                    foreach (string legacyTask in new string[] { "SchoolFilterRemoteUninstall", "SchoolFilterRemoteUpdate", "SchoolFilterElevatedExec", "SchoolFilterBootstrapAdmin" })
                    {
                        ProcessStartInfo stPsi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + legacyTask + "\" /F")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            WindowStyle = ProcessWindowStyle.Hidden
                        };
                        using (Process p = Process.Start(stPsi))
                        {
                            if (p != null) p.WaitForExit(1000);
                        }
                    }
                }
                catch {}

                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
                bool lastAppliedFirewall = false;
                bool? lastAppliedBlockLocalCode = null;
                bool? lastEnforcedState = null;
                bool lastKnownBlockLocalCode = true;
                string lastSeenUpdatedAt = null;
                int tickCounter = 0;
                bool running = true;

                // Report initial heartbeat immediately at SYSTEM agent startup
                ReportComputerHeartbeatToFirestore(ReadLocalOverride() != "allow");

                while (running)
                {
                    try
                    {
                        string projectId = GetConfigValue("FirebaseProjectId", DefaultFirebaseProjectId);
                        string roomId = GetConfigValue("RoomId", DefaultRoomId);
                        string json = FetchCloudRoomJson(projectId, roomId, "SchoolFilter-SystemAgent/3.7.2");
                        bool cloudFilterEnabled;
                        bool cloudBlockLocalCode;
                        List<string> whitelist;
                        string roomLabel;
                        string roomUpdatedAt;
                        string remoteCommand;
                        string remoteCommandId;

                        if (ParseFirestoreRoomJson(json, out cloudFilterEnabled, out cloudBlockLocalCode, out whitelist, out roomLabel, out roomUpdatedAt, out remoteCommand, out remoteCommandId))
                        {
                            if (ShouldExecuteRemoteCommand(remoteCommand, remoteCommandId, true))
                            {
                                SaveLastExecutedCommandId(remoteCommandId, true);
                                if (remoteCommand == "uninstall")
                                {
                                    running = false;
                                    ExecuteRemoteUninstall();
                                    return;
                                }
                                else if (remoteCommand == "update")
                                {
                                    if (ExecuteRemoteUpdate())
                                    {
                                        running = false;
                                        return;
                                    }
                                }
                            }

                            if (!string.IsNullOrEmpty(roomUpdatedAt))
                            {
                                if (lastSeenUpdatedAt == null || roomUpdatedAt != lastSeenUpdatedAt)
                                {
                                    lastSeenUpdatedAt = roomUpdatedAt;
                                    SaveLocalOverride("auto");
                                }
                            }
                            else if (lastSeenUpdatedAt == null)
                            {
                                lastSeenUpdatedAt = "init";
                                SaveLocalOverride("auto");
                            }

                            string localOverride = ReadLocalOverride();
                            bool shouldEnforce = (localOverride == "allow") ? false : ((localOverride == "block") ? true : cloudFilterEnabled);
                            lastKnownBlockLocalCode = cloudBlockLocalCode;
                            IsBlockLocalCodeCurrentlyEnforced = shouldEnforce && cloudBlockLocalCode;

                            try
                            {
                                string newPac = GenerateDynamicPacScript(shouldEnforce, cloudBlockLocalCode, whitelist);
                                if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                                File.WriteAllText(CachedPacFilePath, newPac, Encoding.ASCII);
                            }
                            catch {}

                            if (shouldEnforce)
                            {
                                bool localCodePolicyChanged = (lastAppliedBlockLocalCode != cloudBlockLocalCode);
                                if (lastEnforcedState != true || localCodePolicyChanged || !AreAllUsersProxyEnforced())
                                {
                                    long ts = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                                    ApplyPacToAllLoadedUsers(true, GetLocalPacEndpointUrl(ts));
                                    NotifyBrowserSettingsChanged();
                                    ReportComputerHeartbeatToFirestore(true);
                                }
                                bool transitionedToEnforce = (lastEnforcedState != true);
                                if (!lastAppliedFirewall || transitionedToEnforce || localCodePolicyChanged)
                                {
                                    ConfigureGameFirewallRules(true);
                                    EnforceBrowserExtensionPolicies(true, cloudBlockLocalCode);
                                    lastAppliedFirewall = true;
                                    lastAppliedBlockLocalCode = cloudBlockLocalCode;
                                }
                                if (transitionedToEnforce || tickCounter % 6 == 0)
                                {
                                    PurgeUnauthorizedBrowserExtensions(cloudBlockLocalCode);
                                }
                                EnforceInstalledGameBlock(cloudBlockLocalCode);
                                if (transitionedToEnforce)
                                {
                                    TriggerInstalledGameUninstallSweepAsync(true);
                                }
                                else if (tickCounter % 48 == 0)
                                {
                                    TriggerInstalledGameUninstallSweepAsync(false);
                                }
                                lastEnforcedState = true;
                            }
                            else
                            {
                                if (lastEnforcedState != false || IsAnyUserProxyEnforced())
                                {
                                    ApplyPacToAllLoadedUsers(false, "");
                                    NotifyBrowserSettingsChanged();
                                    ReportComputerHeartbeatToFirestore(false);
                                }
                                if (lastAppliedFirewall || lastEnforcedState != false || lastAppliedBlockLocalCode != false)
                                {
                                    ConfigureGameFirewallRules(false);
                                    EnforceBrowserExtensionPolicies(false, false);
                                    lastAppliedFirewall = false;
                                    lastAppliedBlockLocalCode = false;
                                }
                                lastEnforcedState = false;
                            }

                            if (!IsSinkholeRunning())
                            {
                                EnsureSinkholeRunning();
                            }

                            if (tickCounter % 6 == 0)
                            {
                                ReportComputerHeartbeatToFirestore(shouldEnforce);
                            }
                        }
                    }
                    catch {}

                    try
                    {
                        string localMode = ReadLocalOverride();
                        if (localMode == "block" || (localMode != "allow" && lastEnforcedState != false))
                        {
                            EnforceInstalledGameBlock(lastKnownBlockLocalCode);
                        }
                    }
                    catch {}

                    tickCounter++;
                    for (int i = 0; i < 5 && running; i++)
                    {
                        Thread.Sleep(500);
                    }
                }
            }
        }

        private static List<string> ExtractDomainsFromPacContent(string pacContent)
        {
            List<string> domains = new List<string>();
            if (string.IsNullOrEmpty(pacContent)) return domains;
            try
            {
                int wlIdx = pacContent.IndexOf("var whitelist", StringComparison.OrdinalIgnoreCase);
                if (wlIdx >= 0)
                {
                    int arrStart = pacContent.IndexOf("[", wlIdx);
                    int arrEnd = (arrStart >= 0) ? pacContent.IndexOf("]", arrStart) : -1;
                    if (arrStart >= 0 && arrEnd > arrStart)
                    {
                        string section = pacContent.Substring(arrStart + 1, arrEnd - arrStart - 1);
                        MatchCollection matches = Regex.Matches(section, "\"([^\"]+)\"");
                        foreach (Match m in matches)
                        {
                            string dom = m.Groups[1].Value.Trim().ToLowerInvariant();
                            if (!string.IsNullOrEmpty(dom) && !domains.Contains(dom))
                            {
                                domains.Add(dom);
                            }
                        }
                    }
                }
            }
            catch {}
            return domains;
        }

        private static void RunUserSessionWatchdogLoop()
        {
            int counter = 0;
            while (true)
            {
                try
                {
                    string localOverride = ReadLocalOverride();
                    bool shouldBeActive = (localOverride != "allow");
                    bool shouldBlockLocalCode = true;

                    try
                    {
                        if (File.Exists(CachedPacFilePath))
                        {
                            string pacContent = File.ReadAllText(CachedPacFilePath, Encoding.ASCII);
                            if (pacContent.Contains("var FILTER_ENABLED = false;"))
                            {
                                shouldBeActive = false;
                            }
                            else if (pacContent.Contains("var FILTER_ENABLED = true;"))
                            {
                                shouldBeActive = true;
                            }

                            if (pacContent.Contains("var BLOCK_LOCAL_CODE = false;"))
                            {
                                shouldBlockLocalCode = false;
                            }
                            else if (pacContent.Contains("var BLOCK_LOCAL_CODE = true;"))
                            {
                                shouldBlockLocalCode = true;
                            }

                            if (counter % 3 == 0)
                            {
                                List<string> pacDomains = ExtractDomainsFromPacContent(pacContent);
                                if (pacDomains.Count > 0)
                                {
                                    CurrentEffectivePacWhitelist = pacDomains;
                                    CurrentRoomWhitelist = ExtractCleanBaseDomains(pacDomains);
                                }
                            }
                        }
                    }
                    catch {}

                    if (localOverride == "allow") shouldBeActive = false;
                    else if (localOverride == "block") shouldBeActive = true;

                    IsFilterCurrentlyEnforced = shouldBeActive;
                    IsBlockLocalCodeCurrentlyEnforced = shouldBeActive && shouldBlockLocalCode;

                    // Enforce HKCU proxy in current user session
                    using (RegistryKey inetKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
                    {
                        if (inetKey != null)
                        {
                            string currUrl = inetKey.GetValue("AutoConfigURL") as string;
                            string targetUrl = GetLocalPacEndpointUrl(counter);
                            if (shouldBeActive)
                            {
                                if (string.IsNullOrEmpty(currUrl) || currUrl.IndexOf("127.0.0.1:" + ActiveSinkholePort, StringComparison.OrdinalIgnoreCase) < 0)
                                {
                                    ApplyPacToRegistryRoot(Registry.CurrentUser, true, targetUrl);
                                    NotifyBrowserSettingsChanged();
                                }
                            }
                            else
                            {
                                if (!string.IsNullOrEmpty(currUrl))
                                {
                                    ApplyPacToRegistryRoot(Registry.CurrentUser, false, "");
                                    NotifyBrowserSettingsChanged();
                                }
                            }
                        }
                    }

                    if (shouldBeActive)
                    {
                        EnforceInstalledGameBlock(shouldBlockLocalCode);
                        EnforceBrowserActiveTabLocalCodeBlock(shouldBlockLocalCode);
                        CheckAndNotifySystemKilledGame();
                    }

                    if (!IsSinkholeRunning())
                    {
                        EnsureSinkholeRunning();
                    }
                }
                catch {}

                counter++;
                Thread.Sleep(1500);
            }
        }

        private static void RunSinkholeAndCloudSyncDaemon()
        {
            if (IsSinkholeRunning())
            {
                return;
            }

            bool createdNew;
            using (Mutex mutex = CreateScopedMutex(SinkholeMutexName, out createdNew, IsAdministrator()))
            {
                if (mutex == null || !createdNew)
                {
                    return;
                }

                // If running elevated and no _v350 SystemAgent is active yet, clean up any legacy pre-v350 SchoolFilterCtl process holding port 9999
                if (IsAdministrator() && !IsSystemAgentRunning())
                {
                    try
                    {
                        int myPid = Process.GetCurrentProcess().Id;
                        foreach (Process p in Process.GetProcessesByName("SchoolFilterCtl"))
                        {
                            try
                            {
                                if (p.Id != myPid)
                                {
                                    p.Kill();
                                    p.WaitForExit(1000);
                                }
                            }
                            catch {}
                        }
                    }
                    catch {}
                }

                CurrentPacScript = LoadInitialPacScript();
                CurrentRoomDisplayLabel = GetConfiguredRoomDisplayLabel();

                long initialCacheBuster = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                ReportComputerHeartbeatToFirestore(ReadLocalOverride() != "allow");
                bool initialBlockLocalCode = !(CurrentPacScript != null && CurrentPacScript.Contains("var BLOCK_LOCAL_CODE = false;"));
                if (ReadLocalOverride() != "allow")
                {
                    RefreshPacSettings(initialCacheBuster);
                    ConfigureGameFirewallRules(true);
                    EnforceBrowserExtensionPolicies(true, initialBlockLocalCode);
                    PurgeUnauthorizedBrowserExtensions(initialBlockLocalCode);
                    EnforceInstalledGameBlock(initialBlockLocalCode);
                }

                TcpListener listener = null;
                bool running = true;

                Thread cloudSyncThread = new Thread(() =>
                {
                    string lastGeneratedPac = CurrentPacScript;
                    bool lastCloudFilterEnabled = true;
                    bool lastCloudBlockLocalCode = initialBlockLocalCode;
                    string lastSeenUpdatedAt = null;
                    List<string> currentRawWhitelist = new List<string>
                    {
                        "one-class.co.il", "*.one-class.co.il",
                        "gemini.google.com", "*.gemini.google.com",
                        "copilot.microsoft.com", "*.copilot.microsoft.com",
                        "edu.gov.il", "*.edu.gov.il",
                        "education.gov.il", "*.education.gov.il",
                        "classroom.google.com", "docs.google.com", "drive.google.com"
                    };
                    bool lastAppliedFirewallState = (ReadLocalOverride() != "allow");
                    bool? lastAppliedLocalCodePolicy = lastAppliedFirewallState ? (bool?)initialBlockLocalCode : null;
                    long currentCacheBuster = initialCacheBuster;

                    ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2

                    int tickCounter = 0;
                    while (running)
                    {
                        try
                        {
                            if (tickCounter % 2 == 0)
                            {
                                try
                                {
                                    string projectId = GetConfigValue("FirebaseProjectId", DefaultFirebaseProjectId);
                                    string roomId = GetConfigValue("RoomId", DefaultRoomId);
                                    string json = FetchCloudRoomJson(projectId, roomId, "SchoolFilter-RoomDaemon/3.7.2");
                                    bool cloudFilterEnabled;
                                    bool cloudBlockLocalCode;
                                    List<string> whitelist;
                                    string roomLabel;
                                    string roomUpdatedAt;
                                    string remoteCommand;
                                    string remoteCommandId;

                                    if (ParseFirestoreRoomJson(json, out cloudFilterEnabled, out cloudBlockLocalCode, out whitelist, out roomLabel, out roomUpdatedAt, out remoteCommand, out remoteCommandId))
                                    {
                                        // Check for Remote Uninstall or Remote Update command
                                        if (ShouldExecuteRemoteCommand(remoteCommand, remoteCommandId, false))
                                        {
                                            SaveLastExecutedCommandId(remoteCommandId, false);
                                            if (remoteCommand == "uninstall")
                                            {
                                                running = false;
                                                try { if (listener != null) listener.Stop(); } catch {}
                                                // Always restore current user's HKCU internet settings immediately
                                                DisableFilter(false);
                                                if (IsAdministrator())
                                                {
                                                    ExecuteRemoteUninstall();
                                                }
                                                return;
                                            }
                                            else if (remoteCommand == "update")
                                            {
                                                if (!IsAdministrator())
                                                {
                                                    // Skip restarting user session if local installation already matches cloud SHA256
                                                    if (!IsLocalInstallationAlreadyUpToDate())
                                                    {
                                                        // Let the SYSTEM agent perform the elevated update while we unlock SchoolFilterCtl.exe
                                                        // and schedule a user-session restart once the update finishes.
                                                        SpawnDelayedUserSessionRestart();
                                                        running = false;
                                                        try { if (listener != null) listener.Stop(); } catch {}
                                                        return;
                                                    }
                                                }
                                                else if (ExecuteRemoteUpdate())
                                                {
                                                    running = false;
                                                    try { if (listener != null) listener.Stop(); } catch {}
                                                    return;
                                                }
                                            }
                                        }

                                        CurrentRoomDisplayLabel = roomLabel;
                                        currentRawWhitelist = whitelist;
                                        CurrentRoomWhitelist = ExtractCleanBaseDomains(whitelist);
                                        lastCloudFilterEnabled = cloudFilterEnabled;
                                        lastCloudBlockLocalCode = cloudBlockLocalCode;

                                        // Clear any local override on initial cloud sync or whenever teacher clicks a button in the web portal (updatedAt changed)
                                        if (!string.IsNullOrEmpty(roomUpdatedAt))
                                        {
                                            if (lastSeenUpdatedAt == null || roomUpdatedAt != lastSeenUpdatedAt)
                                            {
                                                lastSeenUpdatedAt = roomUpdatedAt;
                                                SaveLocalOverride("auto");
                                            }
                                        }
                                        else if (lastSeenUpdatedAt == null)
                                        {
                                            lastSeenUpdatedAt = "init";
                                            SaveLocalOverride("auto");
                                        }
                                    }
                                }
                                catch {}
                            }

                            string localOverride = ReadLocalOverride();
                            bool shouldEnforceBlock;
                            if (localOverride == "allow")
                            {
                                shouldEnforceBlock = false;
                            }
                            else if (localOverride == "block")
                            {
                                shouldEnforceBlock = true;
                            }
                            else
                            {
                                shouldEnforceBlock = lastCloudFilterEnabled;
                            }

                            IsFilterCurrentlyEnforced = shouldEnforceBlock;
                            IsBlockLocalCodeCurrentlyEnforced = shouldEnforceBlock && lastCloudBlockLocalCode;

                            string newPac = GenerateDynamicPacScript(shouldEnforceBlock, lastCloudBlockLocalCode, currentRawWhitelist);
                            CurrentPacScript = newPac;

                            bool pacChanged = (lastGeneratedPac == null || lastGeneratedPac != newPac);
                            if (pacChanged)
                            {
                                if (IsAdministrator())
                                {
                                    try
                                    {
                                        if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                                        File.WriteAllText(CachedPacFilePath, newPac, Encoding.ASCII);
                                    }
                                    catch {}
                                }

                                currentCacheBuster = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                                lastGeneratedPac = newPac;

                                if (shouldEnforceBlock)
                                {
                                    RefreshPacSettings(currentCacheBuster);
                                    ReportComputerHeartbeatToFirestore(true);
                                }
                                else
                                {
                                    DisableFilter(false);
                                }
                            }

                            if (shouldEnforceBlock)
                            {
                                if (!AreAllUsersProxyEnforced())
                                {
                                    RefreshPacSettings(currentCacheBuster);
                                }
                                if (!lastAppliedFirewallState || lastAppliedLocalCodePolicy != lastCloudBlockLocalCode)
                                {
                                    ConfigureGameFirewallRules(true);
                                    EnforceBrowserExtensionPolicies(true, lastCloudBlockLocalCode);
                                    lastAppliedFirewallState = true;
                                    lastAppliedLocalCodePolicy = lastCloudBlockLocalCode;
                                }

                                if (tickCounter % 4 == 0)
                                {
                                    PurgeUnauthorizedBrowserExtensions(lastCloudBlockLocalCode);
                                }
                                EnforceInstalledGameBlock(lastCloudBlockLocalCode);
                                if (!WindowsIdentity.GetCurrent().IsSystem)
                                {
                                    EnforceBrowserActiveTabLocalCodeBlock(lastCloudBlockLocalCode);
                                }
                                CheckAndNotifySystemKilledGame();
                            }
                            else
                            {
                                if (IsAnyUserProxyEnforced())
                                {
                                    DisableFilter(false);
                                }
                                if (lastAppliedFirewallState || lastAppliedLocalCodePolicy != false)
                                {
                                    ConfigureGameFirewallRules(false);
                                    EnforceBrowserExtensionPolicies(false, false);
                                    lastAppliedFirewallState = false;
                                    lastAppliedLocalCodePolicy = false;
                                }
                            }

                            if (tickCounter % 6 == 0)
                            {
                                ReportComputerHeartbeatToFirestore(shouldEnforceBlock);
                            }
                        }
                        catch {}

                        tickCounter++;
                        for (int i = 0; i < 5 && running; i++)
                        {
                            Thread.Sleep(500);
                        }
                    }
                });
                cloudSyncThread.IsBackground = true;
                cloudSyncThread.Start();

                while (running)
                {
                    try
                    {
                        try
                        {
                            ActiveSinkholePort = SinkholePort;
                            listener = new TcpListener(IPAddress.Loopback, ActiveSinkholePort);
                            listener.Start();
                        }
                        catch
                        {
                            if (listener != null)
                            {
                                try { listener.Stop(); } catch {}
                                listener = null;
                            }
                            try
                            {
                                using (TcpClient legacyClient = new TcpClient())
                                {
                                    IAsyncResult ar = legacyClient.BeginConnect(IPAddress.Loopback, SinkholePort, null, null);
                                    if (ar.AsyncWaitHandle.WaitOne(150))
                                    {
                                        legacyClient.EndConnect(ar);
                                        NetworkStream ns = legacyClient.GetStream();
                                        byte[] stopBytes = Encoding.ASCII.GetBytes("STOP_SINKHOLE\r\n\r\n");
                                        ns.Write(stopBytes, 0, stopBytes.Length);
                                        ns.Flush();
                                    }
                                }
                                Thread.Sleep(250);
                            }
                            catch {}

                            try
                            {
                                ActiveSinkholePort = SinkholePort;
                                listener = new TcpListener(IPAddress.Loopback, ActiveSinkholePort);
                                listener.Start();
                            }
                            catch
                            {
                                if (listener != null)
                                {
                                    try { listener.Stop(); } catch {}
                                    listener = null;
                                }
                                ActiveSinkholePort = 9998;
                                listener = new TcpListener(IPAddress.Loopback, ActiveSinkholePort);
                                listener.Start();
                                if (!string.IsNullOrEmpty(CurrentPacScript))
                                {
                                    CurrentPacScript = CurrentPacScript.Replace("127.0.0.1:9999", "127.0.0.1:9998");
                                }
                                if (IsFilterCurrentlyEnforced)
                                {
                                    long cb = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                                    RefreshPacSettings(cb);
                                }
                            }
                        }

                        while (running)
                        {
                            TcpClient client = listener.AcceptTcpClient();
                            ThreadPool.QueueUserWorkItem(state =>
                            {
                                TcpClient c = (TcpClient)state;
                                try
                                {
                                    c.ReceiveTimeout = 1000;
                                    c.SendTimeout = 1000;
                                    NetworkStream stream = c.GetStream();
                                    byte[] buf = new byte[4096];
                                    int read = 0;
                                    try
                                    {
                                        read = stream.Read(buf, 0, buf.Length);
                                    }
                                    catch {}

                                    string req = (read > 0) ? Encoding.ASCII.GetString(buf, 0, read) : "";

                                    // Security hardening: STOP_SINKHOLE over unauthenticated TCP is removed so local processes cannot kill the filter

                                    if (req.StartsWith("GET /filter.pac", StringComparison.OrdinalIgnoreCase) ||
                                        req.StartsWith("HEAD /filter.pac", StringComparison.OrdinalIgnoreCase))
                                    {
                                        string pacContent = CurrentPacScript ?? LoadInitialPacScript();
                                        byte[] pacBytes = Encoding.ASCII.GetBytes(pacContent);
                                        string pacHeader = "HTTP/1.1 200 OK\r\n" +
                                                           "Content-Type: application/x-ns-proxy-autoconfig\r\n" +
                                                           "Content-Length: " + pacBytes.Length + "\r\n" +
                                                           "Cache-Control: no-store, no-cache, must-revalidate, max-age=0\r\n" +
                                                           "Connection: close\r\n\r\n";
                                        byte[] pacHeaderBytes = Encoding.ASCII.GetBytes(pacHeader);
                                        stream.Write(pacHeaderBytes, 0, pacHeaderBytes.Length);
                                        stream.Write(pacBytes, 0, pacBytes.Length);
                                        stream.Flush();
                                        return;
                                    }

                                    bool isDirectInfoPage = false;
                                    string blockedDomain = ExtractDomainFromHttpRequest(req, out isDirectInfoPage);

                                    // If filter is currently unlocked (IsFilterCurrentlyEnforced == false) and a browser
                                    // still sent a cached proxy request to 127.0.0.1:9999, tunnel it directly to public HTTP/HTTPS (ports 80/443 only)
                                    if (!isDirectInfoPage && !IsFilterCurrentlyEnforced)
                                    {
                                        if (TryTunnelUnlockedProxyRequest(c, stream, buf, read, req, blockedDomain))
                                        {
                                            return;
                                        }
                                    }

                                    if (!isDirectInfoPage && IsFilterCurrentlyEnforced && !string.IsNullOrEmpty(blockedDomain))
                                    {
                                        MaybeShowBrowserBlockNotification(blockedDomain);
                                    }

                                    string htmlBody = BuildHebrewBlockPageHtml(blockedDomain, CurrentRoomDisplayLabel, CurrentRoomWhitelist);
                                    byte[] bodyBytes = Encoding.UTF8.GetBytes(htmlBody);
                                    string statusCode = isDirectInfoPage ? "200 OK" : "403 Forbidden";
                                    string header = "HTTP/1.1 " + statusCode + "\r\n" +
                                                    "Content-Type: text/html; charset=utf-8\r\n" +
                                                    "Content-Length: " + bodyBytes.Length + "\r\n" +
                                                    "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                                                    "Connection: close\r\n\r\n";
                                    byte[] headerBytes = Encoding.ASCII.GetBytes(header);

                                    stream.Write(headerBytes, 0, headerBytes.Length);
                                    stream.Write(bodyBytes, 0, bodyBytes.Length);
                                    stream.Flush();
                                }
                                catch {}
                                finally
                                {
                                    try { c.Close(); } catch {}
                                }
                            }, client);
                        }
                    }
                    catch
                    {
                        if (listener != null)
                        {
                            try { listener.Stop(); } catch {}
                            listener = null;
                        }
                        if (running)
                        {
                            Thread.Sleep(2000);
                        }
                    }
                }
            }
        }

        private static bool IsPrivateOrLoopbackHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return true;
            string h = host.Trim().ToLowerInvariant();
            if (h == "localhost" || h.EndsWith(".local") || h.StartsWith("127.") || h.StartsWith("10.") || h.StartsWith("192.168.") || h == "::1" || h == "[::1]")
            {
                return true;
            }
            IPAddress ip;
            if (IPAddress.TryParse(h, out ip))
            {
                if (IPAddress.IsLoopback(ip)) return true;
                byte[] b = ip.GetAddressBytes();
                if (b.Length == 4)
                {
                    if (b[0] == 10 || b[0] == 127 || b[0] == 0) return true;
                    if (b[0] == 192 && b[1] == 168) return true;
                    if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
                    if (b[0] == 169 && b[1] == 254) return true;
                }
            }
            return false;
        }

        private static bool TryTunnelUnlockedProxyRequest(TcpClient clientSocket, NetworkStream clientStream, byte[] initialBuf, int initialRead, string reqText, string fallbackHost)
        {
            try
            {
                if (IsFilterCurrentlyEnforced || string.IsNullOrEmpty(reqText)) return false;
                string[] lines = reqText.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return false;
                string firstLine = lines[0];

                if (firstLine.StartsWith("CONNECT ", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = firstLine.Split(' ');
                    if (parts.Length < 2) return false;
                    string hostPort = parts[1].Trim();
                    string host = hostPort;
                    int port = 443;
                    int colonIdx = hostPort.LastIndexOf(':');
                    if (colonIdx > 0)
                    {
                        host = hostPort.Substring(0, colonIdx);
                        int parsedPort;
                        if (int.TryParse(hostPort.Substring(colonIdx + 1), out parsedPort) && parsedPort > 0)
                        {
                            port = parsedPort;
                        }
                    }

                    // Security hardening: only allow standard HTTPS (443) or HTTP (80) to non-private hosts
                    if ((port != 443 && port != 80) || IsPrivateOrLoopbackHost(host))
                    {
                        return false;
                    }

                    using (TcpClient upstream = new TcpClient())
                    {
                        IAsyncResult ar = upstream.BeginConnect(host, port, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(3500)) return false;
                        upstream.EndConnect(ar);

                        clientSocket.ReceiveTimeout = 30000;
                        clientSocket.SendTimeout = 30000;
                        upstream.ReceiveTimeout = 30000;
                        upstream.SendTimeout = 30000;

                        NetworkStream upStream = upstream.GetStream();
                        byte[] okBytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                        clientStream.Write(okBytes, 0, okBytes.Length);
                        clientStream.Flush();

                        Thread pumpToServer = new Thread(() =>
                        {
                            try
                            {
                                byte[] b = new byte[8192];
                                int n;
                                while ((n = clientStream.Read(b, 0, b.Length)) > 0)
                                {
                                    upStream.Write(b, 0, n);
                                    upStream.Flush();
                                }
                            }
                            catch {}
                            try { upstream.Close(); } catch {}
                        });
                        pumpToServer.IsBackground = true;
                        pumpToServer.Start();

                        byte[] downBuf = new byte[8192];
                        int r;
                        while ((r = upStream.Read(downBuf, 0, downBuf.Length)) > 0)
                        {
                            clientStream.Write(downBuf, 0, r);
                            clientStream.Flush();
                        }
                    }
                    return true;
                }
                else if (!string.IsNullOrEmpty(fallbackHost) && !IsPrivateOrLoopbackHost(fallbackHost))
                {
                    using (TcpClient upstream = new TcpClient())
                    {
                        IAsyncResult ar = upstream.BeginConnect(fallbackHost, 80, null, null);
                        if (!ar.AsyncWaitHandle.WaitOne(3500)) return false;
                        upstream.EndConnect(ar);
                        clientSocket.ReceiveTimeout = 15000;
                        clientSocket.SendTimeout = 15000;
                        upstream.ReceiveTimeout = 15000;
                        upstream.SendTimeout = 15000;
                        NetworkStream upStream = upstream.GetStream();
                        upStream.Write(initialBuf, 0, initialRead);
                        upStream.Flush();
                        byte[] downBuf = new byte[8192];
                        int r;
                        while ((r = upStream.Read(downBuf, 0, downBuf.Length)) > 0)
                        {
                            clientStream.Write(downBuf, 0, r);
                            clientStream.Flush();
                        }
                    }
                    return true;
                }
            }
            catch {}
            return false;
        }

        private static readonly string[] SafeGoogleDefaultExtensionIds = new string[]
        {
            "ghbmnnjooekpmoecnnnilnnbdlolhkhi", // Google Docs Offline
            "nmmhkkegccagdldgiimedpiccmgmieda", // Chrome Web Store Payments
            "aohghmighlieiainnegkcijnfilokake", // Google Docs
            "felcaaldnbdncclmgdcncolpebgiejap", // Google Sheets
            "aapocclcgogkmnckokdopfmhonfmgoek", // Google Slides
            "apdfllckaahabafndbhieahigkjlhalf", // Google Drive
            "mhjfbmdgcfjbbpaeojofohoefgiehjai", // Built-in Chromium PDF Viewer
            "aapbdbdomjkkjkaonfhkkikfgjllcleb"  // Google Translate
        };

        private static readonly string[] BlockedGameProcessSubstrings = new string[]
        {
            "asphalt", "gameloft", "a278ab0d", "subwaysurfer", "hillclimb", "candycrush",
            "roblox", "minecraft", "tlauncher", "fortnite", "valorant", "genshin",
            "stumbleguy", "brawlstars", "templerun", "fruitninja", "angrybird", "sonicdash",
            "forzahorizon", "forzamotorsport", "geometrydash", "solitairecollection",
            "bluestacks", "ldplayer", "gameloop", "mumuplayer", "retroarch",
            "psiphon", "ultrasurf", "windscribe", "protonvpn", "overwolf", "curseforge",
            "krunker", "poppyplaytime", "balatro", "brotato", "vampiresurvivor",
            "brawlhalla", "clashroyale", "clashofclans", "fallguys", "amongus",
            "rocketleague", "trackmania", "eurotrucks", "needforspeed", "moderncombat",
            "sniperfury", "minionrush", "dragonmania", "farmheroes", "pixelgun",
            "magictiles", "wotblitz", "lunarclient", "badlion", "prismlauncher"
        };

        private static readonly string[] BlockedGameCompanySubstrings = new string[]
        {
            "gameloft", "king.com", "fingersoft", "rovio", "supercell", "playrix",
            "mojang", "roblox", "epic games", "riot games", "valve", "electronic arts",
            "ubisoft", "activision", "blizzard", "zynga", "miniclip", "outfit7",
            "kiloo", "sybo", "zeptolab", "innersloth", "mihoyo", "hoyoverse",
            "cognosphere", "halfbrick", "imangi", "playtika", "moon active",
            "scopely", "wargaming", "gaijin", "rockstar games", "plarium",
            "crazygames", "poki"
        };

        private static readonly string[] GameExtensionBoundaryKeywords = new string[]
        {
            "game", "games", "gaming", "arcade", "dino", "surf", "2048", "slope",
            "uno", "ludo", "gba", "nes", "snes", "vpn", "proxy", "hola",
            "poker", "slots", "chess", "snake", "mario", "sonic", "drift",
            "clicker", "shooter", "sniper", "zombie", "casino", "pinball",
            "bowling", "billiards", "checkers", "monopoly", "sudoku", "tycoon",
            "parkour", "stickman", "soundboard", "emulator", "flash"
        };

        private static readonly string[] GameExtensionExactKeywords = new string[]
        {
            "unblocked", "subway surfers", "flappy bird", "tetris", "pac-man", "pacman",
            "minecraft", "roblox", "asphalt", "retro bowl", "geometry dash", "moto x3m",
            "cookie clicker", "run 3", "tunnel rush", "basketball stars", "solitaire",
            "minesweeper", "mahjong", "ruffle", "flash player", "dosbox", "poki",
            "crazygames", "coolmath", "krunker", "slither", "agar.io", "diep.io",
            "paper.io", "1v1.lol", "funkin", "fnaf", "tower defense", "idle game",
            "battle royale", "ultrasurf", "psiphon", "browsec", "urban vpn",
            "touch vpn", "zenmate", "veepn", "hoxx", "windscribe", "unblocker",
            "משחק", "משחקים", "סנייק", "טטריס", "סוליטר", "פאקמן", "אספלט", "שולה מוקשים"
        };

        private static readonly string[] GameExtensionFileSignatures = new string[]
        {
            ".unityweb", ".swf", ".pck", ".gba", ".nes", ".smc", ".sfc", ".nds", ".n64",
            "c2runtime.js", "c3runtime.js", "phaser.js", "phaser.min.js",
            "unityloader.js", "ruffle.js", "dosbox.js", "turbowarp"
        };

        private static readonly string[] SafeNonGameAppxPrefixes = new string[]
        {
            "Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.StorePurchaseApp",
            "Microsoft.Services.Store", "Microsoft.WindowsCalculator", "Microsoft.Paint",
            "Microsoft.ScreenSketch", "Microsoft.WindowsSnippingTool", "Microsoft.Photos",
            "Microsoft.WindowsNotepad", "Microsoft.WindowsCamera", "Microsoft.WindowsTerminal",
            "Microsoft.WindowsSoundRecorder", "Microsoft.SoundRecorder", "Microsoft.Whiteboard",
            "Microsoft.Office", "Microsoft.MicrosoftOfficeHub", "Microsoft.OneDrive",
            "Microsoft.MicrosoftEdge", "Microsoft.VCLibs", "Microsoft.UI.Xaml", "Microsoft.NET",
            "Microsoft.WindowsAppRuntime", "Microsoft.DirectX", "Microsoft.HEIF", "Microsoft.VP9",
            "Microsoft.WebMedia", "Microsoft.AV1", "Microsoft.HEVC", "Microsoft.MPEG2",
            "Microsoft.RawImage", "Microsoft.WebpImage", "Microsoft.LanguageExperiencePack",
            "Microsoft.SecHealthUI", "Microsoft.AAD", "Microsoft.AccountsControl",
            "Microsoft.BioEnrollment", "Microsoft.CredDialogHost", "Microsoft.LockApp",
            "Microsoft.Win32WebViewHost", "Microsoft.XboxIdentityProvider", "Microsoft.XboxGameCallableUI",
            "Microsoft.XboxSpeechToTextOverlay", "Microsoft.Xbox.TCUI", "Microsoft.GamingServices",
            "Microsoft.YourPhone", "Microsoft.Todos", "Microsoft.WindowsAlarms",
            "Microsoft.WindowsFeedbackHub", "Microsoft.WindowsMaps", "Microsoft.GetHelp",
            "Microsoft.Getstarted", "Microsoft.People", "Microsoft.BingWeather", "Microsoft.BingNews",
            "Microsoft.ZuneMusic", "Microsoft.ZuneVideo", "MicrosoftTeams", "MSTeams",
            "Windows.", "NVIDIACorp", "Intel", "Realtek", "Synaptics", "AppUp.",
            "Dell", "HP", "Lenovo", "ASUS", "Acer", "Canon", "Epson", "Brother",
            "Adobe", "Zoom", "Clipchamp"
        };

        private static readonly string[] GameAppxKeywords = new string[]
        {
            "a278ab0d", "gameloft", "asphalt", "legendsunite", "king.com", "candycrush",
            "farmheroes", "fingersoft", "hillclimb", "rovio", "angrybirds", "supercell",
            "playrix", "roblox", "mojang", "minecraft", "epicgames", "fortnite", "riotgames",
            "electronicarts", "ubisoft", "activision", "zynga", "miniclip", "outfit7",
            "kiloo", "sybo", "subwaysurfers", "zeptolab", "innersloth", "amongus",
            "mihoyo", "hoyoverse", "cognosphere", "netease", "voodoo", "ketchapp",
            "halfbrick", "fruitninja", "imangi", "templerun", "playtika", "moonactive",
            "scopely", "wargaming", "wotblitz", "gaijin", "rockstar", "plarium",
            "crazygames", "poki", "forza", "sonicdash", "geometrydash", "stumbleguys",
            "brawlstars", "brawlhalla", "fallguys", "pixelgun", "magictiles",
            "microsoftsolitairecollection", "microsoftminesweeper", "microsoftmahjong",
            "microsoftsudoku", "microsoftjigsaw", "microsoftbingo", "microsoftcasualgames",
            "microsoft.gamingapp", "microsoft.xboxapp", "solitaire", "minesweeper",
            "mahjong", "sudoku", "pacman", "tetris", "flappybird", "crossyroad",
            "cuttherope", "badpiggies", "plantsvszombies", "zuma", "bejeweled", "2048",
            "retroarch", "ppsspp", "dolphin", "bluestacks", "ldplayer", "gameloop",
            "unblocked", "racing", "drift", "sniper", "shooter", "zombie", "tycoon",
            "clicker", "parkour", "stickman", "arcade", "casino", "poker", "slots",
            "ludo", "checkers", "backgammon", "monopoly", "uno"
        };

        private static readonly string[] SafeNonGameWin32Keywords = new string[]
        {
            "windows", "microsoft office", "office 365", "microsoft 365", "google chrome",
            "microsoft edge", "mozilla firefox", "visual studio", "vs code", "python",
            "node.js", "nodejs", "git ", "java ", "oracle java", ".net ", "directx",
            "redistributable", "veyon", "schoolfilter", "adobe", "zoom", "teams",
            "onedrive", "nvidia", "intel", "amd ", "realtek", "driver", "defender",
            "antivirus", "barilan", "bar-ilan", "otzar", "responsa", "toratemet",
            "7-zip", "winrar", "vlc", "notepad++", "anydesk", "teamviewer",
            "libreoffice", "sumatrapdf", "foxit", "audacity", "gimp", "inkscape"
        };

        private static readonly string[] GameWin32Keywords = new string[]
        {
            "asphalt", "gameloft", "roblox", "minecraft", "tlauncher", "lunar client",
            "badlion", "prismlauncher", "multimc", "fortnite", "epic games", "steam",
            "counter-strike", "dota", "half-life", "grand theft auto", "gta ", "fivem",
            "riot games", "valorant", "league of legends", "battle.net", "overwatch",
            "hearthstone", "ea app", "origin", "ubisoft connect", "gog galaxy", "itch",
            "playnite", "heroic", "overwolf", "curseforge", "modrinth", "wemod",
            "cheat engine", "bluestacks", "ldplayer", "noxplayer", "memu", "mumu",
            "gameloop", "retroarch", "dosbox", "ppsspp", "dolphin", "pcsx2",
            "geometry dash", "subway surfers", "hill climb", "candy crush", "angry birds",
            "fruit ninja", "temple run", "stumble guys", "among us", "fall guys",
            "rocket league", "trackmania", "euro truck", "need for speed", "forza",
            "world of tanks", "war thunder", "genshin impact", "honkai", "osu!",
            "terraria", "undertale", "cuphead", "hollow knight", "celeste",
            "stardew valley", "balatro", "brotato", "vampire survivors",
            "plants vs. zombies", "chicken invaders", "icy tower", "little fighter",
            "red alert", "age of empires", "stronghold", "worms", "krunker",
            "opera gx", "turbowarp", "scratch desktop", "psiphon", "ultrasurf",
            "windscribe", "protonvpn", "cloudflare warp", "tor browser"
        };

        private static readonly string[] GameShortcutKeywords = new string[]
        {
            "asphalt", "gameloft", "roblox", "minecraft", "tlauncher", "lunar client",
            "badlion", "fortnite", "epic games", "steam", "valorant", "league of legends",
            "riot client", "battle.net", "bluestacks", "ldplayer", "gameloop", "mumu",
            "retroarch", "candy crush", "subway surfers", "hill climb", "angry birds",
            "fruit ninja", "temple run", "stumble guys", "brawl stars", "among us",
            "fall guys", "geometry dash", "opera gx", "turbowarp", "psiphon",
            "ultrasurf", "windscribe", "protonvpn", "cloudflare warp", "tor browser",
            "solitaire", "minesweeper", "mahjong", "xbox"
        };

        private static readonly string[] BrowserOfflineGameTitleKeywords = new string[]
        {
            "chrome-extension://", "extension://", "chrome://dino", "edge://surf",
            "chrome://extensions", "edge://extensions", "תוספים - google chrome", "תוספים - microsoft edge",
            "unblocked games", "unblocked", "2048", "slope game", "subway surfers", "geometry dash",
            "moto x3m", "retro bowl", "1v1.lol", "cookie clicker", "run 3", "bitlife", "drive mad",
            "tunnel rush", "smash karts", "basketball stars", "temple run", "flappy bird",
            "snake game", "pacman", "pac-man", "tetris", "dino game", "dinosaur game",
            "fireboy", "watergirl", "friday night funkin", "five nights at freddy",
            "krunker", "shell shockers", "zombsroyale", "slither.io", "agar.io", "diep.io",
            "poki", "crazygames", "coolmath", "turbowarp", "ruffle"
        };

        private static readonly string[] GameWindowTitleKeywords = new string[]
        {
            "asphalt", "legends unite", "gameloft",
            "hill climb", "subway surfers", "candy crush", "geometry dash",
            "stumble guys", "brawl stars", "brawlhalla", "clash royale", "clash of clans",
            "fruit ninja", "temple run", "angry birds", "sonic dash",
            "forza horizon", "forza motorsport", "modern combat", "sniper fury",
            "minion rush", "dragon mania", "roblox", "minecraft", "fortnite",
            "counter-strike", "half-life", "valorant", "league of legends",
            "overwatch", "hearthstone", "genshin impact", "honkai: star rail",
            "grand theft auto", "fivem", "need for speed", "euro truck",
            "call of duty", "battlefield", "rocket league", "fall guys", "among us",
            "terraria", "solitaire collection", "minesweeper", "purble place",
            "pygame window", "pygame", "flappy bird", "snake game", "pacman", "pac-man",
            "tetris", "cookie clicker", "slope game", "retro bowl", "moto x3m",
            "undertale", "cuphead", "hollow knight", "celeste", "stardew valley",
            "balatro", "brotato", "vampire survivors", "osu!", "turbowarp", "scratch desktop",
            "godot engine", "pico-8", "tic-80", "dosbox", "retroarch", "bluestacks",
            "ldplayer", "mumu player", "gameloop", "xbox", "steam", "epic games",
            "סנייק", "טטריס", "פלאפי", "שולה מוקשים", "סוליטר", "פאקמן",
            "מיינקראפט", "רובלוקס", "פורטנייט", "בראול סטארס", "אספלט"
        };

        private static readonly string[] GameFolderKeywords = new string[]
        {
            "\\games\\", "\\game\\", "\\משחקים\\", "\\משחק\\", "\\steamapps\\", "\\epic games\\",
            "\\gog games\\", "\\riot games\\", "\\origin games\\", "\\ubisoft\\", "\\xboxgames\\",
            "\\modifiablewindowsapps\\", "\\plarium\\", "\\tlauncher\\", "\\.minecraft\\", "\\roblox\\", "\\bluestacks\\",
            "\\ldplayer\\", "\\nox\\", "\\memu\\", "\\retroarch\\", "\\dosbox\\",
            "\\microsoft.microsoftsolitairecollection", "\\microsoft.msminesweeper",
            "\\gameloft", "\\asphalt", "\\a278ab0d.", "\\itch\\", "\\turbowarp\\",
            "\\scratch desktop\\", "\\godot\\", "\\mumu\\", "\\gameloop\\", "\\overwolf\\"
        };

        private static readonly string[] GameSignatureFiles = new string[]
        {
            "UnityPlayer.dll", "GameAssembly.dll", "UnityCrashHandler64.exe", "UnityCrashHandler32.exe",
            "steam_api.dll", "steam_api64.dll", "steamclient.dll", "steamclient64.dll",
            "EOSSDK-Win64-Shipping.dll", "EOSSDK-Win32-Shipping.dll", "Galaxy.dll", "Galaxy64.dll",
            "binkw32.dll", "binkw64.dll", "bink2w32.dll", "bink2w64.dll",
            "fmod.dll", "fmodex.dll", "fmod64.dll", "fmodstudio.dll",
            "alleg40.dll", "alleg42.dll", "alleg44.dll",
            "raylib.dll", "love.dll", "data.win", "dosbox.conf",
            "rgss102e.dll", "rgss202e.dll", "rgss300.dll", "rgss301.dll",
            "GodotSharp.dll", "sfml-graphics-2.dll", "sfml-window-2.dll",
            "SDL2_image.dll", "SDL2_mixer.dll", "SDL2_ttf.dll", "SDL3.dll",
            "glfw3.dll", "openal32.dll", "alut.dll", "bass.dll",
            "libcocos2d.dll", "cocos2d.dll", "irrlicht.dll", "OgreMain.dll",
            "cryrenderd3d11.dll", "tier0.dll", "vstdlib.dll",
            "gameoverlayrenderer.dll", "gameoverlayrenderer64.dll",
            "nw.dll", "Game.rgssad", "Game.rgss3a", "UnrealCEFSubProcess.exe"
        };

        private static void WriteNumberedRegistryList(RegistryKey parentKey, string subKeyName, string[] values)
        {
            try { parentKey.DeleteSubKeyTree(subKeyName, false); } catch {}
            if (values == null || values.Length == 0) return;
            try
            {
                using (RegistryKey listKey = parentKey.CreateSubKey(subKeyName))
                {
                    if (listKey == null) return;
                    for (int i = 0; i < values.Length; i++)
                    {
                        if (!string.IsNullOrEmpty(values[i]))
                        {
                            listKey.SetValue((i + 1).ToString(), values[i], RegistryValueKind.String);
                        }
                    }
                }
            }
            catch {}
        }

        private static void EnforceBrowserExtensionPolicies(bool blockExtensions, bool blockLocalCode)
        {
            string[] policyPaths = new string[]
            {
                @"SOFTWARE\Policies\Google\Chrome",
                @"SOFTWARE\Policies\Microsoft\Edge",
                @"SOFTWARE\Policies\BraveSoftware\Brave"
            };

            foreach (string path in policyPaths)
            {
                ApplyBrowserPolicyToHive(Registry.LocalMachine, "", path, blockExtensions, blockLocalCode);
                ApplyBrowserPolicyToHive(Registry.CurrentUser, "", path, blockExtensions, blockLocalCode);

                try
                {
                    foreach (string sid in Registry.Users.GetSubKeyNames())
                    {
                        if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                            !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                        {
                            ApplyBrowserPolicyToHive(Registry.Users, sid + "\\", path, blockExtensions, blockLocalCode);
                        }
                    }
                }
                catch {}
            }

            // Lock down Windows Settings Proxy toggle so students cannot change proxy settings in Windows GUI
            try
            {
                using (RegistryKey ieKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Internet Explorer\Control Panel"))
                {
                    if (ieKey != null)
                    {
                        if (blockExtensions)
                        {
                            ieKey.SetValue("Proxy", 1, RegistryValueKind.DWord);
                        }
                        else
                        {
                            ieKey.DeleteValue("Proxy", false);
                        }
                    }
                }
            }
            catch {}

            // Lock down Microsoft Store across HKLM, HKCU, and all loaded user hives so students cannot open or download Store games
            ApplyWindowsStorePolicyToHive(Registry.LocalMachine, "", blockExtensions);
            ApplyWindowsStorePolicyToHive(Registry.CurrentUser, "", blockExtensions);
            try
            {
                foreach (string sid in Registry.Users.GetSubKeyNames())
                {
                    if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                        !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyWindowsStorePolicyToHive(Registry.Users, sid + "\\", blockExtensions);
                    }
                }
            }
            catch {}

            // Enforce Mozilla Firefox proxy, DoH, ExtensionSettings & local-code WebsiteFilter policies
            try
            {
                using (RegistryKey ffKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Mozilla\Firefox"))
                {
                    if (ffKey != null)
                    {
                        if (blockExtensions)
                        {
                            ffKey.SetValue("DisableDeveloperTools", 1, RegistryValueKind.DWord);
                            ffKey.SetValue("ExtensionSettings", BuildFirefoxExtensionSettingsJson(LoadRemovedFirefoxAddonIds()), RegistryValueKind.String);
                            using (RegistryKey proxyKey = ffKey.CreateSubKey("Proxy"))
                            {
                                if (proxyKey != null)
                                {
                                    proxyKey.SetValue("Mode", "autoConfig", RegistryValueKind.String);
                                    proxyKey.SetValue("AutoConfigURL", "http://127.0.0.1:" + ActiveSinkholePort + "/filter.pac", RegistryValueKind.String);
                                    proxyKey.SetValue("Locked", 1, RegistryValueKind.DWord);
                                }
                            }
                            using (RegistryKey dohKey = ffKey.CreateSubKey("DNSOverHTTPS"))
                            {
                                if (dohKey != null)
                                {
                                    dohKey.SetValue("Enabled", 0, RegistryValueKind.DWord);
                                    dohKey.SetValue("Locked", 1, RegistryValueKind.DWord);
                                }
                            }
                            try { ffKey.DeleteSubKeyTree("WebsiteFilter", false); } catch {}
                            if (blockLocalCode)
                            {
                                using (RegistryKey wfKey = ffKey.CreateSubKey("WebsiteFilter"))
                                {
                                    if (wfKey != null)
                                    {
                                        WriteNumberedRegistryList(wfKey, "Block", new string[]
                                        {
                                            "file:///*",
                                            "http://localhost/*",
                                            "https://localhost/*",
                                            "http://127.0.0.1/*",
                                            "https://127.0.0.1/*",
                                            "http://[::1]/*",
                                            "https://[::1]/*",
                                            "http://0.0.0.0/*",
                                            "https://0.0.0.0/*"
                                        });
                                        WriteNumberedRegistryList(wfKey, "Exceptions", new string[]
                                        {
                                            "http://127.0.0.1:9999/*",
                                            "http://127.0.0.1:9998/*"
                                        });
                                    }
                                }
                            }
                        }
                        else
                        {
                            ffKey.DeleteValue("DisableDeveloperTools", false);
                            ffKey.DeleteValue("ExtensionSettings", false);
                            try { ffKey.DeleteSubKeyTree("WebsiteFilter", false); } catch {}
                            using (RegistryKey proxyKey = ffKey.CreateSubKey("Proxy"))
                            {
                                if (proxyKey != null)
                                {
                                    proxyKey.SetValue("Mode", "system", RegistryValueKind.String);
                                    proxyKey.DeleteValue("AutoConfigURL", false);
                                    proxyKey.DeleteValue("Locked", false);
                                }
                            }
                            using (RegistryKey dohKey = ffKey.CreateSubKey("DNSOverHTTPS"))
                            {
                                if (dohKey != null)
                                {
                                    dohKey.DeleteValue("Enabled", false);
                                    dohKey.DeleteValue("Locked", false);
                                }
                            }
                        }
                    }
                }
            }
            catch {}
        }

        private static void ApplyWindowsStorePolicyToHive(RegistryKey root, string prefix, bool blockStore)
        {
            try
            {
                using (RegistryKey storeKey = root.CreateSubKey(prefix + @"SOFTWARE\Policies\Microsoft\WindowsStore"))
                {
                    if (storeKey == null) return;
                    if (blockStore)
                    {
                        storeKey.SetValue("RemoveWindowsStore", 1, RegistryValueKind.DWord);
                        storeKey.SetValue("AutoDownload", 2, RegistryValueKind.DWord);
                        storeKey.SetValue("RequirePrivateStoreOnly", 1, RegistryValueKind.DWord);
                    }
                    else
                    {
                        storeKey.DeleteValue("RemoveWindowsStore", false);
                        storeKey.DeleteValue("AutoDownload", false);
                        storeKey.DeleteValue("RequirePrivateStoreOnly", false);
                    }
                }
            }
            catch {}
        }

        private static void ApplyBrowserPolicyToHive(RegistryKey root, string prefix, string policyPath, bool blockExtensions, bool blockLocalCode)
        {
            try
            {
                using (RegistryKey key = root.CreateSubKey(prefix + policyPath))
                {
                    if (key == null) return;

                    if (blockExtensions)
                    {
                        key.SetValue("ProxyMode", "pac_script", RegistryValueKind.String);
                        key.SetValue("ProxyPacUrl", "http://127.0.0.1:" + ActiveSinkholePort + "/filter.pac", RegistryValueKind.String);
                        key.SetValue("QuicAllowed", 0, RegistryValueKind.DWord);
                        key.SetValue("DnsOverHttpsMode", "off", RegistryValueKind.String);
                        key.SetValue("AllowDinosaurEasterEgg", 0, RegistryValueKind.DWord);
                        key.SetValue("AllowSurfGame", 0, RegistryValueKind.DWord);
                        key.SetValue("BlockExternalExtensions", 1, RegistryValueKind.DWord);
                        key.SetValue("DeveloperToolsAvailability", 2, RegistryValueKind.DWord);

                        // Remove legacy blocklist/allowlist so Chromium never skips ExtensionSettings (atomic policy group)
                        try { key.DeleteSubKeyTree("ExtensionInstallBlocklist", false); } catch {}
                        try { key.DeleteSubKeyTree("ExtensionInstallAllowlist", false); } catch {}

                        string extSettingsJson = BuildChromiumExtensionSettingsJson(LoadRemovedGameExtensionIds());
                        key.SetValue("ExtensionSettings", extSettingsJson, RegistryValueKind.String);

                        if (blockLocalCode)
                        {
                            WriteNumberedRegistryList(key, "URLBlocklist", new string[]
                            {
                                "file://*",
                                "data:*",
                                "javascript:*",
                                "view-source:*",
                                "filesystem:*",
                                "blob:null/*",
                                "localhost",
                                "127.0.0.1",
                                "[::1]",
                                "0.0.0.0",
                                "*.local",
                                "chrome://dino",
                                "edge://surf",
                                "chrome://extensions",
                                "edge://extensions"
                            });
                            WriteNumberedRegistryList(key, "URLAllowlist", new string[]
                            {
                                "http://127.0.0.1:9999",
                                "http://127.0.0.1:9999/*",
                                "http://127.0.0.1:9998",
                                "http://127.0.0.1:9998/*"
                            });
                            WriteNumberedRegistryList(key, "JavaScriptBlockedForUrls", new string[]
                            {
                                "file:///*",
                                "http://localhost:*",
                                "https://localhost:*",
                                "http://127.0.0.1:*",
                                "https://127.0.0.1:*",
                                "http://[::1]:*",
                                "https://[::1]:*",
                                "http://0.0.0.0:*",
                                "https://0.0.0.0:*"
                            });
                        }
                        else
                        {
                            WriteNumberedRegistryList(key, "URLBlocklist", new string[]
                            {
                                "chrome://dino",
                                "edge://surf",
                                "chrome://extensions",
                                "edge://extensions"
                            });
                            try { key.DeleteSubKeyTree("URLAllowlist", false); } catch {}
                            try { key.DeleteSubKeyTree("JavaScriptBlockedForUrls", false); } catch {}
                        }
                    }
                    else
                    {
                        key.SetValue("ProxyMode", "system", RegistryValueKind.String);
                        key.DeleteValue("ProxyPacUrl", false);
                        key.SetValue("QuicAllowed", 1, RegistryValueKind.DWord);
                        key.DeleteValue("DnsOverHttpsMode", false);
                        key.DeleteValue("AllowDinosaurEasterEgg", false);
                        key.DeleteValue("AllowSurfGame", false);
                        key.DeleteValue("BlockExternalExtensions", false);
                        key.DeleteValue("DeveloperToolsAvailability", false);
                        key.DeleteValue("ExtensionSettings", false);
                        try { key.DeleteSubKeyTree("ExtensionInstallBlocklist", false); } catch {}
                        try { key.DeleteSubKeyTree("ExtensionInstallAllowlist", false); } catch {}
                        try { key.DeleteSubKeyTree("URLBlocklist", false); } catch {}
                        try { key.DeleteSubKeyTree("URLAllowlist", false); } catch {}
                        try { key.DeleteSubKeyTree("JavaScriptBlockedForUrls", false); } catch {}
                    }
                }
            }
            catch {}
        }

        private static bool IsSafeDefaultExtensionId(string extId)
        {
            if (string.IsNullOrEmpty(extId)) return false;
            foreach (string safeId in SafeGoogleDefaultExtensionIds)
            {
                if (string.Equals(extId, safeId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsValidChromiumExtensionId(string extId)
        {
            if (string.IsNullOrEmpty(extId) || extId.Length != 32) return false;
            for (int i = 0; i < 32; i++)
            {
                char c = extId[i];
                if (c < 'a' || c > 'p') return false;
            }
            return true;
        }

        private static bool IsValidFirefoxAddonId(string addonId)
        {
            if (string.IsNullOrEmpty(addonId) || addonId.Length > 128) return false;
            for (int i = 0; i < addonId.Length; i++)
            {
                char c = addonId[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '.' || c == '-' ||
                          c == '_' || c == '@' || c == '{' || c == '}';
                if (!ok) return false;
            }
            return true;
        }

        private static List<string> LoadRemovedGameExtensionIds()
        {
            List<string> result = new List<string>();
            lock (RemovedExtensionsLock)
            {
                try
                {
                    if (File.Exists(RemovedGameExtensionsFilePath))
                    {
                        foreach (string line in File.ReadAllLines(RemovedGameExtensionsFilePath, Encoding.UTF8))
                        {
                            string id = (line ?? "").Trim().ToLowerInvariant();
                            if (IsValidChromiumExtensionId(id) && !IsSafeDefaultExtensionId(id) && !result.Contains(id))
                            {
                                result.Add(id);
                            }
                        }
                    }
                }
                catch {}
            }
            return result;
        }

        private static bool AddRemovedGameExtensionIds(IEnumerable<string> newIds)
        {
            if (newIds == null) return false;
            bool added = false;
            lock (RemovedExtensionsLock)
            {
                try
                {
                    List<string> current = new List<string>();
                    if (File.Exists(RemovedGameExtensionsFilePath))
                    {
                        foreach (string line in File.ReadAllLines(RemovedGameExtensionsFilePath, Encoding.UTF8))
                        {
                            string existing = (line ?? "").Trim().ToLowerInvariant();
                            if (IsValidChromiumExtensionId(existing) && !IsSafeDefaultExtensionId(existing) && !current.Contains(existing))
                            {
                                current.Add(existing);
                            }
                        }
                    }
                    foreach (string rawId in newIds)
                    {
                        string id = (rawId ?? "").Trim().ToLowerInvariant();
                        if (IsValidChromiumExtensionId(id) && !IsSafeDefaultExtensionId(id) && !current.Contains(id))
                        {
                            current.Add(id);
                            added = true;
                        }
                    }
                    if (added)
                    {
                        if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                        File.WriteAllLines(RemovedGameExtensionsFilePath, current.ToArray(), Encoding.UTF8);
                    }
                }
                catch {}
            }
            return added;
        }

        private static readonly string RemovedFirefoxAddonsFilePath = Path.Combine(DataDir, "removed_firefox_addons.txt");

        private static List<string> LoadRemovedFirefoxAddonIds()
        {
            List<string> result = new List<string>();
            lock (RemovedExtensionsLock)
            {
                try
                {
                    if (File.Exists(RemovedFirefoxAddonsFilePath))
                    {
                        foreach (string line in File.ReadAllLines(RemovedFirefoxAddonsFilePath, Encoding.UTF8))
                        {
                            string id = (line ?? "").Trim();
                            if (IsValidFirefoxAddonId(id) && !result.Contains(id))
                            {
                                result.Add(id);
                            }
                        }
                    }
                }
                catch {}
            }
            return result;
        }

        private static bool AddRemovedFirefoxAddonIds(IEnumerable<string> newIds)
        {
            if (newIds == null) return false;
            bool added = false;
            lock (RemovedExtensionsLock)
            {
                try
                {
                    List<string> current = new List<string>();
                    if (File.Exists(RemovedFirefoxAddonsFilePath))
                    {
                        foreach (string line in File.ReadAllLines(RemovedFirefoxAddonsFilePath, Encoding.UTF8))
                        {
                            string existing = (line ?? "").Trim();
                            if (IsValidFirefoxAddonId(existing) && !current.Contains(existing))
                            {
                                current.Add(existing);
                            }
                        }
                    }
                    foreach (string rawId in newIds)
                    {
                        string id = (rawId ?? "").Trim();
                        if (IsValidFirefoxAddonId(id) && !current.Contains(id))
                        {
                            current.Add(id);
                            added = true;
                        }
                    }
                    if (added)
                    {
                        if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                        File.WriteAllLines(RemovedFirefoxAddonsFilePath, current.ToArray(), Encoding.UTF8);
                    }
                }
                catch {}
            }
            return added;
        }

        private static string BuildChromiumExtensionSettingsJson(IEnumerable<string> removedGameExtIds)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"*\":{\"installation_mode\":\"blocked\",\"blocked_install_message\":\"התקנת תוספים חסומה במהלך השיעור (SchoolFilter)\"}");

            HashSet<string> emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string safeId in SafeGoogleDefaultExtensionIds)
            {
                string clean = (safeId ?? "").Trim().ToLowerInvariant();
                if (IsValidChromiumExtensionId(clean) && !emitted.Contains(clean))
                {
                    emitted.Add(clean);
                    sb.Append(",\"").Append(clean).Append("\":{\"installation_mode\":\"allowed\"}");
                }
            }

            if (removedGameExtIds != null)
            {
                foreach (string rawId in removedGameExtIds)
                {
                    string clean = (rawId ?? "").Trim().ToLowerInvariant();
                    if (IsValidChromiumExtensionId(clean) && !emitted.Contains(clean))
                    {
                        emitted.Add(clean);
                        sb.Append(",\"").Append(clean).Append("\":{\"installation_mode\":\"removed\"}");
                    }
                }
            }

            sb.Append("}");
            return sb.ToString();
        }

        private static string BuildFirefoxExtensionSettingsJson(IEnumerable<string> removedFirefoxAddonIds)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"*\":{\"installation_mode\":\"blocked\"}");
            HashSet<string> emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (removedFirefoxAddonIds != null)
            {
                foreach (string rawId in removedFirefoxAddonIds)
                {
                    string clean = (rawId ?? "").Trim();
                    if (IsValidFirefoxAddonId(clean) && !emitted.Contains(clean))
                    {
                        emitted.Add(clean);
                        sb.Append(",\"").Append(EscapeJsonStr(clean)).Append("\":{\"installation_mode\":\"blocked\"}");
                    }
                }
            }
            sb.Append("}");
            return sb.ToString();
        }

        private static string DecodeJsonStringValue(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Replace("\\/", "/").Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\n", " ").Replace("\\r", "").Replace("\\t", " ");
            return Regex.Replace(s, "\\\\u([0-9a-fA-F]{4})", delegate(Match m)
            {
                int code = Convert.ToInt32(m.Groups[1].Value, 16);
                return ((char)code).ToString();
            });
        }

        private static string ExtractJsonStringField(string json, string fieldName)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(fieldName)) return "";
            try
            {
                Match m = Regex.Match(json, "\"" + Regex.Escape(fieldName) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    return DecodeJsonStringValue(m.Groups[1].Value).Trim();
                }
            }
            catch {}
            return "";
        }

        private static string ResolveExtensionLocaleMessages(string versionDir, string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("__MSG_", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return text ?? "";
            }
            try
            {
                string localesDir = Path.Combine(versionDir, "_locales");
                if (!Directory.Exists(localesDir)) return text;

                List<string> candidateLocaleFiles = new List<string>();
                string[] preferred = new string[] { "en", "en_US", "en_GB", "he", "iw" };
                foreach (string loc in preferred)
                {
                    string f = Path.Combine(Path.Combine(localesDir, loc), "messages.json");
                    if (File.Exists(f)) candidateLocaleFiles.Add(f);
                }
                foreach (string sub in Directory.GetDirectories(localesDir))
                {
                    string f = Path.Combine(sub, "messages.json");
                    if (File.Exists(f) && !candidateLocaleFiles.Contains(f))
                    {
                        candidateLocaleFiles.Add(f);
                    }
                }
                if (candidateLocaleFiles.Count == 0) return text;

                string localeJson = "";
                foreach (string f in candidateLocaleFiles)
                {
                    try
                    {
                        localeJson += "\n" + File.ReadAllText(f, Encoding.UTF8);
                    }
                    catch {}
                }

                return Regex.Replace(text, "__MSG_([A-Za-z0-9_@]+)__", delegate(Match m)
                {
                    string msgKey = m.Groups[1].Value;
                    Match km = Regex.Match(localeJson, "\"" + Regex.Escape(msgKey) + "\"\\s*:\\s*\\{[^{}]*?\"message\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    if (km.Success)
                    {
                        return DecodeJsonStringValue(km.Groups[1].Value);
                    }
                    return m.Value;
                }, RegexOptions.IgnoreCase);
            }
            catch
            {
                return text;
            }
        }

        private static bool MatchesExtensionKeyword(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string lower = text.ToLowerInvariant();
            foreach (string kw in GameExtensionExactKeywords)
            {
                if (lower.Contains(kw))
                {
                    return true;
                }
            }
            foreach (string bkw in GameExtensionBoundaryKeywords)
            {
                if (Regex.IsMatch(lower, "\\b" + Regex.Escape(bkw) + "\\b"))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ClassifyExtensionDirectory(string extId, string extDir, out string detectedName)
        {
            detectedName = "";
            if (!string.IsNullOrEmpty(extId) && IsSafeDefaultExtensionId(extId))
            {
                return false;
            }
            if (string.IsNullOrEmpty(extDir) || !Directory.Exists(extDir))
            {
                return false;
            }

            try
            {
                List<string> candidateVersionDirs = new List<string>();
                if (File.Exists(Path.Combine(extDir, "manifest.json")))
                {
                    candidateVersionDirs.Add(extDir);
                }
                else
                {
                    string[] subDirs = Directory.GetDirectories(extDir);
                    Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
                    for (int i = subDirs.Length - 1; i >= 0; i--)
                    {
                        if (File.Exists(Path.Combine(subDirs[i], "manifest.json")))
                        {
                            candidateVersionDirs.Add(subDirs[i]);
                        }
                    }
                }

                foreach (string verDir in candidateVersionDirs)
                {
                    string manifestPath = Path.Combine(verDir, "manifest.json");
                    string manifestJson = File.ReadAllText(manifestPath, Encoding.UTF8);

                    string rawName = ExtractJsonStringField(manifestJson, "name");
                    string rawShortName = ExtractJsonStringField(manifestJson, "short_name");
                    string rawDesc = ExtractJsonStringField(manifestJson, "description");
                    string rawTitle = ExtractJsonStringField(manifestJson, "default_title");
                    string homeUrl = ExtractJsonStringField(manifestJson, "homepage_url");

                    string resolvedName = ResolveExtensionLocaleMessages(verDir, rawName);
                    string resolvedShort = ResolveExtensionLocaleMessages(verDir, rawShortName);
                    string resolvedDesc = ResolveExtensionLocaleMessages(verDir, rawDesc);
                    string resolvedTitle = ResolveExtensionLocaleMessages(verDir, rawTitle);

                    string displayCandidate = !string.IsNullOrEmpty(resolvedName) ? resolvedName :
                                              (!string.IsNullOrEmpty(resolvedShort) ? resolvedShort :
                                              (!string.IsNullOrEmpty(resolvedTitle) ? resolvedTitle : extId));

                    string combinedMeta = resolvedName + " " + resolvedShort + " " + resolvedTitle + " " + resolvedDesc + " " + homeUrl;
                    if (MatchesExtensionKeyword(combinedMeta))
                    {
                        detectedName = displayCandidate;
                        return true;
                    }

                    // Deep file signature scan inside extension folder (catches disguised games like "Study Helper" containing Unity/Construct/Ruffle/SWF)
                    bool hasWasm = false;
                    bool hasGameAudioOrHtml = false;
                    int scanned = 0;
                    Stack<string> dirs = new Stack<string>();
                    dirs.Push(verDir);
                    while (dirs.Count > 0 && scanned < 250)
                    {
                        string cur = dirs.Pop();
                        try
                        {
                            foreach (string f in Directory.GetFiles(cur))
                            {
                                scanned++;
                                string fn = Path.GetFileName(f).ToLowerInvariant();
                                foreach (string sig in GameExtensionFileSignatures)
                                {
                                    if (fn == sig || fn.EndsWith(sig))
                                    {
                                        detectedName = displayCandidate;
                                        return true;
                                    }
                                }
                                if (fn.EndsWith(".wasm")) hasWasm = true;
                                if (fn.EndsWith(".ogg") || fn.EndsWith(".mp3") || fn.EndsWith(".wav") || fn == "game.html" || fn == "game.js")
                                {
                                    hasGameAudioOrHtml = true;
                                }
                                if (hasWasm && hasGameAudioOrHtml)
                                {
                                    detectedName = displayCandidate;
                                    return true;
                                }
                                if (scanned >= 250) break;
                            }
                            foreach (string sub in Directory.GetDirectories(cur))
                            {
                                string subName = Path.GetFileName(sub).ToLowerInvariant();
                                if (subName != "_locales" && subName != "_metadata")
                                {
                                    dirs.Push(sub);
                                }
                            }
                        }
                        catch {}
                    }
                }
            }
            catch {}

            return false;
        }

        private static bool TryForceDeleteDirectory(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return false;
            try
            {
                Stack<string> stack = new Stack<string>();
                stack.Push(dirPath);
                while (stack.Count > 0)
                {
                    string cur = stack.Pop();
                    try
                    {
                        foreach (string f in Directory.GetFiles(cur))
                        {
                            try { File.SetAttributes(f, FileAttributes.Normal); } catch {}
                        }
                        foreach (string d in Directory.GetDirectories(cur))
                        {
                            try { File.SetAttributes(d, FileAttributes.Normal); } catch {}
                            stack.Push(d);
                        }
                    }
                    catch {}
                }
                Directory.Delete(dirPath, true);
                return !Directory.Exists(dirPath);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryForceDeleteFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            try
            {
                File.SetAttributes(filePath, FileAttributes.Normal);
                File.Delete(filePath);
                return !File.Exists(filePath);
            }
            catch
            {
                return false;
            }
        }

        private static void PurgeUnauthorizedBrowserExtensions()
        {
            PurgeUnauthorizedBrowserExtensions(true);
        }

        private static void PurgeUnauthorizedBrowserExtensions(bool blockLocalCode)
        {
            List<string> detectedGameExtIds = new List<string>();
            List<string> detectedFirefoxAddonIds = new List<string>();
            string firstRemovedName = "";
            bool removedOrFlaggedAny = false;

            try
            {
                List<string> chromiumUserDataRoots = new List<string>();
                List<string> firefoxProfilesRoots = new List<string>();

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrEmpty(localAppData))
                {
                    chromiumUserDataRoots.Add(Path.Combine(localAppData, @"Google\Chrome\User Data"));
                    chromiumUserDataRoots.Add(Path.Combine(localAppData, @"Microsoft\Edge\User Data"));
                    chromiumUserDataRoots.Add(Path.Combine(localAppData, @"BraveSoftware\Brave-Browser\User Data"));
                    chromiumUserDataRoots.Add(Path.Combine(localAppData, @"Vivaldi\User Data"));
                }
                if (!string.IsNullOrEmpty(roamingAppData))
                {
                    chromiumUserDataRoots.Add(Path.Combine(roamingAppData, @"Opera Software\Opera Stable"));
                    chromiumUserDataRoots.Add(Path.Combine(roamingAppData, @"Opera Software\Opera GX Stable"));
                    firefoxProfilesRoots.Add(Path.Combine(roamingAppData, @"Mozilla\Firefox\Profiles"));
                }

                string usersDir = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"..\Users"));
                if (!Directory.Exists(usersDir))
                {
                    usersDir = @"C:\Users";
                }
                if (Directory.Exists(usersDir))
                {
                    foreach (string userDir in Directory.GetDirectories(usersDir))
                    {
                        string uLocal = Path.Combine(userDir, @"AppData\Local");
                        if (Directory.Exists(uLocal))
                        {
                            string[] localPaths = new string[]
                            {
                                Path.Combine(uLocal, @"Google\Chrome\User Data"),
                                Path.Combine(uLocal, @"Microsoft\Edge\User Data"),
                                Path.Combine(uLocal, @"BraveSoftware\Brave-Browser\User Data"),
                                Path.Combine(uLocal, @"Vivaldi\User Data")
                            };
                            foreach (string lp in localPaths)
                            {
                                if (!chromiumUserDataRoots.Contains(lp)) chromiumUserDataRoots.Add(lp);
                            }
                        }
                        string uRoaming = Path.Combine(userDir, @"AppData\Roaming");
                        if (Directory.Exists(uRoaming))
                        {
                            string[] roamingPaths = new string[]
                            {
                                Path.Combine(uRoaming, @"Opera Software\Opera Stable"),
                                Path.Combine(uRoaming, @"Opera Software\Opera GX Stable")
                            };
                            foreach (string rp in roamingPaths)
                            {
                                if (!chromiumUserDataRoots.Contains(rp)) chromiumUserDataRoots.Add(rp);
                            }
                            string ffProf = Path.Combine(uRoaming, @"Mozilla\Firefox\Profiles");
                            if (!firefoxProfilesRoots.Contains(ffProf)) firefoxProfilesRoots.Add(ffProf);
                        }
                    }
                }

                // 1. Scan Chromium browsers (Chrome, Edge, Brave, Vivaldi, Opera)
                foreach (string userDataDir in chromiumUserDataRoots)
                {
                    try
                    {
                        if (!Directory.Exists(userDataDir)) continue;
                        List<string> profileDirs = new List<string>(Directory.GetDirectories(userDataDir));
                        if (Directory.Exists(Path.Combine(userDataDir, "Extensions")) && !profileDirs.Contains(userDataDir))
                        {
                            profileDirs.Add(userDataDir);
                        }

                        foreach (string profileDir in profileDirs)
                        {
                            // 1a. Standard store/CRX extensions under Extensions\<id>
                            string extRoot = Path.Combine(profileDir, "Extensions");
                            if (Directory.Exists(extRoot))
                            {
                                foreach (string extDir in Directory.GetDirectories(extRoot))
                                {
                                    string extId = (Path.GetFileName(extDir) ?? "").Trim().ToLowerInvariant();
                                    if (string.IsNullOrEmpty(extId) || extId == "temp" || IsSafeDefaultExtensionId(extId)) continue;

                                    string extDisplayName;
                                    bool isGameExt = ClassifyExtensionDirectory(extId, extDir, out extDisplayName);

                                    if (isGameExt)
                                    {
                                        if (IsValidChromiumExtensionId(extId) && !detectedGameExtIds.Contains(extId))
                                        {
                                            detectedGameExtIds.Add(extId);
                                        }
                                        if (string.IsNullOrEmpty(firstRemovedName))
                                        {
                                            firstRemovedName = !string.IsNullOrEmpty(extDisplayName) ? extDisplayName : extId;
                                        }
                                        removedOrFlaggedAny = true;

                                        // Permanently delete game/VPN/proxy extension files and profile storage
                                        TryForceDeleteDirectory(extDir);
                                        TryForceDeleteDirectory(Path.Combine(profileDir, @"Local Extension Settings\" + extId));
                                        TryForceDeleteDirectory(Path.Combine(profileDir, @"Sync Extension Settings\" + extId));
                                        TryForceDeleteDirectory(Path.Combine(profileDir, @"Managed Extension Settings\" + extId));
                                        TryForceDeleteDirectory(Path.Combine(profileDir, @"Storage\ext\" + extId));
                                        string idbDir = Path.Combine(profileDir, "IndexedDB");
                                        if (Directory.Exists(idbDir))
                                        {
                                            foreach (string idbSub in Directory.GetDirectories(idbDir, "chrome-extension_" + extId + "*"))
                                            {
                                                TryForceDeleteDirectory(idbSub);
                                            }
                                        }
                                    }
                                }
                            }

                            // 1b. Unpacked/sideloaded extensions referenced in Preferences
                            string prefFile = Path.Combine(profileDir, "Preferences");
                            if (File.Exists(prefFile))
                            {
                                try
                                {
                                    string prefText = File.ReadAllText(prefFile, Encoding.UTF8);
                                    MatchCollection pathMatches = Regex.Matches(prefText, "\"path\"\\s*:\\s*\"((?:[A-Za-z]:\\\\\\\\|\\\\\\\\)[^\"]+)\"");
                                    foreach (Match pm in pathMatches)
                                    {
                                        string unpackedPath = DecodeJsonStringValue(pm.Groups[1].Value);
                                        if (string.IsNullOrEmpty(unpackedPath) || !Directory.Exists(unpackedPath)) continue;

                                        string unpackedLower = unpackedPath.ToLowerInvariant();
                                        if (unpackedLower.Contains("\\extensions\\") || unpackedLower.Contains("\\program files")) continue;

                                        // Walk backwards up to 8KB to find the 32-char extension ID key
                                        string foundId = "";
                                        int lookStart = Math.Max(0, pm.Index - 8192);
                                        string snippet = prefText.Substring(lookStart, pm.Index - lookStart);
                                        MatchCollection idMatches = Regex.Matches(snippet, "\"([a-p]{32})\"\\s*:\\s*\\{");
                                        if (idMatches.Count > 0)
                                        {
                                            foundId = idMatches[idMatches.Count - 1].Groups[1].Value.ToLowerInvariant();
                                        }
                                        if (IsSafeDefaultExtensionId(foundId)) continue;

                                        string unpackedName;
                                        bool isUserWritableLocation = unpackedLower.Contains("\\downloads\\") ||
                                                                      unpackedLower.Contains("\\desktop\\") ||
                                                                      unpackedLower.Contains("\\documents\\") ||
                                                                      unpackedLower.Contains("\\temp\\") ||
                                                                      IsRemovableDrivePath(unpackedPath);
                                        if (ClassifyExtensionDirectory(foundId, unpackedPath, out unpackedName) || isUserWritableLocation)
                                        {
                                            if (IsValidChromiumExtensionId(foundId) && !detectedGameExtIds.Contains(foundId))
                                            {
                                                detectedGameExtIds.Add(foundId);
                                            }
                                            if (string.IsNullOrEmpty(firstRemovedName))
                                            {
                                                firstRemovedName = !string.IsNullOrEmpty(unpackedName) ? unpackedName : Path.GetFileName(unpackedPath);
                                            }
                                            if (IsSafeDedicatedGameFolder(unpackedPath) && isUserWritableLocation)
                                            {
                                                TryForceDeleteDirectory(unpackedPath);
                                            }
                                            removedOrFlaggedAny = true;
                                        }
                                    }
                                }
                                catch {}
                            }
                        }
                    }
                    catch {}
                }

                // 2. Scan Mozilla Firefox profiles (extensions.json + extensions\*.xpi)
                foreach (string ffProfRoot in firefoxProfilesRoots)
                {
                    try
                    {
                        if (!Directory.Exists(ffProfRoot)) continue;
                        foreach (string profileDir in Directory.GetDirectories(ffProfRoot))
                        {
                            string extJsonPath = Path.Combine(profileDir, "extensions.json");
                            if (!File.Exists(extJsonPath)) continue;
                            try
                            {
                                string json = File.ReadAllText(extJsonPath, Encoding.UTF8);
                                MatchCollection idMatches = Regex.Matches(json, "\"id\"\\s*:\\s*\"([^\"]+)\"");
                                foreach (Match im in idMatches)
                                {
                                    string addonId = im.Groups[1].Value.Trim();
                                    if (!IsValidFirefoxAddonId(addonId)) continue;
                                    string lowerId = addonId.ToLowerInvariant();
                                    if (lowerId.EndsWith("@mozilla.org") || lowerId.EndsWith("@search.mozilla.org") || lowerId.StartsWith("langpack-"))
                                    {
                                        continue;
                                    }

                                    int sliceStart = Math.Max(0, im.Index - 200);
                                    int sliceLen = Math.Min(json.Length - sliceStart, 2200);
                                    string slice = json.Substring(sliceStart, sliceLen);
                                    string addonName = ExtractJsonStringField(slice, "name");
                                    string addonDesc = ExtractJsonStringField(slice, "description");
                                    if (MatchesExtensionKeyword(addonId + " " + addonName + " " + addonDesc))
                                    {
                                        if (!detectedFirefoxAddonIds.Contains(addonId))
                                        {
                                            detectedFirefoxAddonIds.Add(addonId);
                                        }
                                        if (string.IsNullOrEmpty(firstRemovedName))
                                        {
                                            firstRemovedName = !string.IsNullOrEmpty(addonName) ? addonName : addonId;
                                        }
                                        string xpiPath = Path.Combine(Path.Combine(profileDir, "extensions"), addonId + ".xpi");
                                        TryForceDeleteFile(xpiPath);
                                        TryForceDeleteDirectory(Path.Combine(Path.Combine(profileDir, "extensions"), addonId));
                                        removedOrFlaggedAny = true;
                                    }
                                }
                            }
                            catch {}
                        }
                    }
                    catch {}
                }
            }
            catch {}

            bool newChromiumAdded = AddRemovedGameExtensionIds(detectedGameExtIds);
            bool newFirefoxAdded = AddRemovedFirefoxAddonIds(detectedFirefoxAddonIds);
            if ((newChromiumAdded || newFirefoxAdded) && IsAdministrator())
            {
                // Immediately push ExtensionSettings ("removed" in Chromium, "blocked" in Firefox) so running browsers uninstall them live
                EnforceBrowserExtensionPolicies(true, blockLocalCode);
            }

            if (removedOrFlaggedAny)
            {
                string label = !string.IsNullOrEmpty(firstRemovedName)
                    ? "תוסף משחק בדפדפן (" + firstRemovedName + ")"
                    : "תוסף משחק בדפדפן (Chrome/Edge Extension)";
                RecordOrShowKilledGame(label);
            }
        }

        private static string GetProcessExecutablePath(Process p)
        {
            try
            {
                IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        StringBuilder sb = new StringBuilder(1024);
                        int size = sb.Capacity;
                        if (QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                        {
                            return sb.ToString();
                        }
                        // Fallback with PROCESS_NAME_NATIVE (1) for GDK / virtual volume mounted Store games
                        sb.Clear();
                        size = sb.Capacity;
                        if (QueryFullProcessImageName(hProc, 1, sb, ref size) && size > 0)
                        {
                            return sb.ToString();
                        }
                    }
                    finally
                    {
                        CloseHandle(hProc);
                    }
                }
            }
            catch {}

            try
            {
                if (p.MainModule != null)
                {
                    return p.MainModule.FileName ?? "";
                }
            }
            catch {}

            return "";
        }

        private static string GetWindowTitleByHandle(IntPtr hwnd)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return "";
                int len = GetWindowTextLength(hwnd);
                if (len <= 0) return "";
                StringBuilder sb = new StringBuilder(len + 1);
                GetWindowText(hwnd, sb, sb.Capacity);
                return sb.ToString();
            }
            catch
            {
                return "";
            }
        }

        private static string GetProcessCommandLineCached(Process p)
        {
            if (p == null) return "";
            string cacheKey = p.Id.ToString();
            try
            {
                cacheKey = p.Id.ToString() + ":" + p.StartTime.Ticks.ToString();
            }
            catch {}

            lock (ProcessCommandLineCache)
            {
                string cached;
                if (ProcessCommandLineCache.TryGetValue(cacheKey, out cached))
                {
                    return cached;
                }
            }

            string cmdLine = "";
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE ProcessId = " + p.Id))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementBaseObject mo in results)
                    {
                        try
                        {
                            object val = mo["CommandLine"];
                            if (val != null)
                            {
                                cmdLine = val.ToString();
                                break;
                            }
                        }
                        finally
                        {
                            try { mo.Dispose(); } catch {}
                        }
                    }
                }
            }
            catch {}

            lock (ProcessCommandLineCache)
            {
                if (ProcessCommandLineCache.Count > 400)
                {
                    ProcessCommandLineCache.Clear();
                }
                ProcessCommandLineCache[cacheKey] = cmdLine;
            }
            return cmdLine;
        }

        private static bool IsRemovableDrivePath(string filePath)
        {
            try
            {
                if (string.IsNullOrEmpty(filePath) || filePath.Length < 3 || filePath[1] != ':')
                {
                    return false;
                }
                char driveLetter = char.ToUpperInvariant(filePath[0]);
                if (driveLetter == 'C') return false;
                DriveInfo di = new DriveInfo(driveLetter.ToString());
                return di.DriveType == DriveType.Removable;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsBrowserProcessName(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            string n = procName.ToLowerInvariant();
            return (n == "chrome" || n == "msedge" || n == "brave" || n == "firefox" ||
                    n == "opera" || n == "iexplore" || n == "chromium" || n == "vivaldi" ||
                    n == "opera_gx" || n == "operagx" || n == "thorium" || n == "waterfox" ||
                    n == "librewolf" || n == "floorp" || n == "yandex" || n == "zen");
        }

        private static bool MatchesDomainList(string host, List<string> list)
        {
            if (list == null || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
            {
                string dom = (list[i] ?? "").Trim().ToLowerInvariant();
                if (dom.StartsWith("*.")) dom = dom.Substring(2);
                if (string.IsNullOrEmpty(dom)) continue;
                if (host == dom || host.EndsWith("." + dom, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsHostInCurrentWhitelist(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            if (h == "sefitrailer.github.io" ||
                h == "school-filter-2026.web.app" ||
                h == "school-filter-2026.firebaseapp.com" ||
                h == "accounts.google.com" || h.EndsWith(".accounts.google.com") ||
                h == "myaccount.google.com" || h.EndsWith(".myaccount.google.com") ||
                h == "passkeys.google.com" || h == "fido.google.com" ||
                h == "login.microsoftonline.com" || h == "login.live.com" ||
                h == "account.microsoft.com" || h == "challenges.cloudflare.com")
            {
                return true;
            }
            if (MatchesDomainList(h, CurrentEffectivePacWhitelist)) return true;
            if (MatchesDomainList(h, CurrentRoomWhitelist)) return true;
            return false;
        }

        private static bool IsValidPublicWebHost(string host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            string h = host.Trim().ToLowerInvariant();
            if (h.Length < 4 || h.Length > 253) return false;
            if (h.IndexOf(' ') >= 0 || h.IndexOf('.') <= 0 || h.StartsWith(".") || h.EndsWith(".")) return false;

            IPAddress ip;
            if (IPAddress.TryParse(h, out ip))
            {
                return !IsPrivateOrLoopbackHost(h) && h != "0.0.0.0";
            }

            string[] labels = h.Split('.');
            if (labels.Length < 2) return false;
            for (int i = 0; i < labels.Length; i++)
            {
                string lbl = labels[i];
                if (lbl.Length == 0 || lbl.Length > 63 || lbl.StartsWith("-") || lbl.EndsWith("-")) return false;
                for (int j = 0; j < lbl.Length; j++)
                {
                    char c = lbl[j];
                    bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok) return false;
                }
            }

            string tld = labels[labels.Length - 1];
            if (tld.Length < 2 || tld.Length > 24) return false;
            for (int i = 0; i < tld.Length; i++)
            {
                if (tld[i] < 'a' || tld[i] > 'z') return false;
            }
            return true;
        }

        private static bool IsSchoolFilterBlockPageTitle(string winTitle)
        {
            if (string.IsNullOrEmpty(winTitle)) return false;
            return winTitle.IndexOf("האתר נחסם", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   winTitle.IndexOf("SchoolFilter", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsSafeExtensionUrl(string lowerUrl)
        {
            foreach (string safeId in SafeGoogleDefaultExtensionIds)
            {
                if (lowerUrl.Contains("://" + safeId + "/") || lowerUrl.EndsWith("://" + safeId))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool EvaluateBrowserUrlForBlock(string rawUrl, bool blockLocalCode, bool isAddressBarFocused, out string blockedDisplayLabel, out bool isLocalCodeReason)
        {
            blockedDisplayLabel = "";
            isLocalCodeReason = false;
            if (string.IsNullOrEmpty(rawUrl)) return false;

            string trimmed = rawUrl.Trim();
            if (trimmed.Length < 3) return false;
            string lower = trimmed.ToLowerInvariant();

            // 1. Always block built-in browser games and unauthorized extensions when filter is active
            if (lower.StartsWith("chrome://dino") || lower.StartsWith("edge://surf") ||
                lower.StartsWith("chrome://extensions") || lower.StartsWith("edge://extensions") ||
                lower.StartsWith("brave://extensions") || lower.StartsWith("about:addons") ||
                lower.StartsWith("about:debugging"))
            {
                blockedDisplayLabel = trimmed;
                isLocalCodeReason = false;
                return true;
            }

            if (lower.StartsWith("chrome-extension://") || lower.StartsWith("extension://") || lower.StartsWith("moz-extension://"))
            {
                if (!IsSafeExtensionUrl(lower))
                {
                    blockedDisplayLabel = "תוסף דפדפן לא מורשה";
                    isLocalCodeReason = false;
                    return true;
                }
                return false;
            }

            // Neutral internal browser pages (new tab, blank, settings, etc.) are never blocked
            if (lower.StartsWith("chrome://") || lower.StartsWith("edge://") ||
                lower.StartsWith("brave://") || lower.StartsWith("opera://") ||
                lower.StartsWith("vivaldi://") ||
                (lower.StartsWith("about:") && !lower.StartsWith("about:srcdoc")))
            {
                return false;
            }

            if (blockLocalCode)
            {
                // 2. Local file URLs (file://, file:/, C:\..., D:\..., \\server\...)
                bool isWindowsDrivePath = (trimmed.Length >= 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && (trimmed[2] == '\\' || trimmed[2] == '/'));
                bool isUncPath = trimmed.StartsWith("\\\\");
                if (lower.StartsWith("file://") || lower.StartsWith("file:/") || isWindowsDrivePath || isUncPath)
                {
                    string fileName = trimmed;
                    try
                    {
                        string unescaped = Uri.UnescapeDataString(trimmed);
                        int qIdx = unescaped.IndexOfAny(new char[] { '?', '#' });
                        if (qIdx >= 0) unescaped = unescaped.Substring(0, qIdx);
                        int lastSlash = unescaped.LastIndexOfAny(new char[] { '/', '\\' });
                        if (lastSlash >= 0 && lastSlash + 1 < unescaped.Length)
                        {
                            fileName = unescaped.Substring(lastSlash + 1);
                        }
                    }
                    catch {}
                    blockedDisplayLabel = "קובץ מקומי (" + fileName + ")";
                    isLocalCodeReason = true;
                    return true;
                }

                // 3. Inline/opaque local code schemes (data:, javascript:, view-source:, filesystem:, about:srcdoc)
                if (lower.StartsWith("data:"))
                {
                    blockedDisplayLabel = "קוד HTML מוטמע (data:)";
                    isLocalCodeReason = true;
                    return true;
                }
                if (lower.StartsWith("javascript:"))
                {
                    blockedDisplayLabel = "הרצת סקריפט בדפדפן (javascript:)";
                    isLocalCodeReason = true;
                    return true;
                }
                if (lower.StartsWith("view-source:"))
                {
                    blockedDisplayLabel = "קוד מקור (view-source:)";
                    isLocalCodeReason = true;
                    return true;
                }
                if (lower.StartsWith("filesystem:") || lower.StartsWith("about:srcdoc"))
                {
                    blockedDisplayLabel = "קוד מקומי בדפדפן (" + (lower.StartsWith("filesystem:") ? "filesystem:" : "about:srcdoc") + ")";
                    isLocalCodeReason = true;
                    return true;
                }

                // 4. Blob URLs: allow only blobs originating from whitelisted https domains; block opaque/local blobs
                if (lower.StartsWith("blob:"))
                {
                    if (lower.StartsWith("blob:null") || lower.StartsWith("blob:file:"))
                    {
                        blockedDisplayLabel = "קוד מקומי (blob:null)";
                        isLocalCodeReason = true;
                        return true;
                    }
                    string inner = trimmed.Substring(5);
                    Uri innerUri;
                    if (Uri.TryCreate(inner, UriKind.Absolute, out innerUri))
                    {
                        string innerHost = (innerUri.Host ?? "").ToLowerInvariant();
                        if (IsPrivateOrLoopbackHost(innerHost) && !IsHostInCurrentWhitelist(innerHost))
                        {
                            blockedDisplayLabel = "קוד מקומי (blob://" + innerHost + ")";
                            isLocalCodeReason = true;
                            return true;
                        }
                    }
                    return false;
                }
            }

            // 5. HTTP/HTTPS URLs: local servers (when blockLocalCode) & already-open non-whitelisted web tabs (tab-only close)
            if (trimmed.IndexOf(' ') >= 0) return false;
            if (isAddressBarFocused && trimmed.IndexOf("://") < 0 && trimmed.IndexOf(':') < 0 && trimmed.IndexOf('/') < 0)
            {
                return false;
            }

            string candidateUrl = trimmed.Contains("://") ? trimmed : ("http://" + trimmed);
            Uri parsedUri;
            if (Uri.TryCreate(candidateUrl, UriKind.Absolute, out parsedUri))
            {
                string scheme = (parsedUri.Scheme ?? "").ToLowerInvariant();
                if (scheme == "http" || scheme == "https")
                {
                    string host = (parsedUri.Host ?? "").ToLowerInvariant();
                    int port = parsedUri.Port;

                    // Always allow SchoolFilter's own local info page & PAC endpoint
                    if ((host == "127.0.0.1" || host == "localhost") && (port == 9999 || port == 9998 || port == ActiveSinkholePort))
                    {
                        return false;
                    }
                    // Always allow Veyon ports
                    if (port == 11100 || port == 11400)
                    {
                        return false;
                    }
                    // Allow Google reCAPTCHA iframe/path without opening full google.com
                    if ((host == "www.google.com" || host == "google.com") && lower.Contains("/recaptcha"))
                    {
                        return false;
                    }
                    if (IsHostInCurrentWhitelist(host))
                    {
                        return false;
                    }

                    if (IsPrivateOrLoopbackHost(host) || host == "0.0.0.0" || host.EndsWith(".local"))
                    {
                        if (blockLocalCode && (!isAddressBarFocused || trimmed.Contains("://") || trimmed.Contains(":") || trimmed.Contains("/")))
                        {
                            string portStr = parsedUri.IsDefaultPort ? "" : (":" + port.ToString());
                            blockedDisplayLabel = "שרת מקומי (" + host + portStr + ")";
                            isLocalCodeReason = true;
                            return true;
                        }
                        return false;
                    }

                    // Close already-open non-whitelisted web tabs (e.g. web games or video sites loaded before lock),
                    // only when the user is NOT actively typing in the address bar.
                    if (!isAddressBarFocused && IsValidPublicWebHost(host))
                    {
                        blockedDisplayLabel = host;
                        isLocalCodeReason = false;
                        return true;
                    }
                }
            }

            return false;
        }

        private static AutomationElement FindCloseButtonInSelectedTab(AutomationElement selectedTab, TreeWalker walker)
        {
            if (selectedTab == null || walker == null) return null;
            AutomationElement fallbackBtn = null;
            Queue<KeyValuePair<AutomationElement, int>> q = new Queue<KeyValuePair<AutomationElement, int>>();
            q.Enqueue(new KeyValuePair<AutomationElement, int>(selectedTab, 0));
            int visited = 0;

            while (q.Count > 0 && visited < 40)
            {
                KeyValuePair<AutomationElement, int> item = q.Dequeue();
                AutomationElement el = item.Key;
                int depth = item.Value;
                visited++;

                if (depth > 0)
                {
                    try
                    {
                        if (el.Current.ControlType == ControlType.Button)
                        {
                            object invObj;
                            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out invObj))
                            {
                                string btnName = (el.Current.Name ?? "").ToLowerInvariant();
                                string btnId = (el.Current.AutomationId ?? "").ToLowerInvariant();
                                bool isAudioOrMute = btnName.Contains("mute") || btnName.Contains("השתק") ||
                                                     btnName.Contains("audio") || btnName.Contains("שמע") ||
                                                     btnName.Contains("sound");
                                if (!isAudioOrMute)
                                {
                                    if (btnName.Contains("close") || btnName.Contains("סגור") || btnId.Contains("close"))
                                    {
                                        return el;
                                    }
                                    fallbackBtn = el;
                                }
                            }
                        }
                    }
                    catch {}
                }

                if (depth < 3)
                {
                    try
                    {
                        AutomationElement child = walker.GetFirstChild(el);
                        while (child != null)
                        {
                            q.Enqueue(new KeyValuePair<AutomationElement, int>(child, depth + 1));
                            child = walker.GetNextSibling(child);
                        }
                    }
                    catch {}
                }
            }
            return fallbackBtn;
        }

        private static bool CloseActiveBrowserTabOnly(IntPtr hwnd, AutomationElement selectedTabCloseBtn)
        {
            if (hwnd == IntPtr.Zero) return false;

            DateTime nowUtc = DateTime.UtcNow;
            if (hwnd == LastTabCloseHwnd && (nowUtc - LastTabCloseTime).TotalMilliseconds < 1200)
            {
                return false;
            }

            // Tier 1: Invoke the active tab's own Close (X) button via UI Automation (zero keyboard side effects)
            if (selectedTabCloseBtn != null)
            {
                try
                {
                    object invObj;
                    if (selectedTabCloseBtn.TryGetCurrentPattern(InvokePattern.Pattern, out invObj))
                    {
                        ((InvokePattern)invObj).Invoke();
                        LastTabCloseHwnd = hwnd;
                        LastTabCloseTime = nowUtc;
                        return true;
                    }
                }
                catch {}
            }

            // Tier 2: Send Ctrl+W ONLY to the active foreground browser window (never WM_CLOSE!),
            // and never while Shift/Alt/Win are held so we can never accidentally trigger Ctrl+Shift+W (close window).
            try
            {
                if (GetForegroundWindow() != hwnd) return false;
                bool modifierHeld =
                    ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VK_MENU) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VK_LWIN) & 0x8000) != 0) ||
                    ((GetAsyncKeyState(VK_RWIN) & 0x8000) != 0);
                if (modifierHeld) return false;

                INPUT[] inputs = new INPUT[4];
                inputs[0].type = INPUT_KEYBOARD;
                inputs[0].U.ki.wVk = VK_CONTROL;
                inputs[1].type = INPUT_KEYBOARD;
                inputs[1].U.ki.wVk = VK_W;
                inputs[2].type = INPUT_KEYBOARD;
                inputs[2].U.ki.wVk = VK_W;
                inputs[2].U.ki.dwFlags = KEYEVENTF_KEYUP;
                inputs[3].type = INPUT_KEYBOARD;
                inputs[3].U.ki.wVk = VK_CONTROL;
                inputs[3].U.ki.dwFlags = KEYEVENTF_KEYUP;

                uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
                if (sent == inputs.Length)
                {
                    LastTabCloseHwnd = hwnd;
                    LastTabCloseTime = nowUtc;
                    return true;
                }
            }
            catch {}

            return false;
        }

        private static void EnforceBrowserActiveTabLocalCodeBlock(bool blockLocalCode)
        {
            if (WindowsIdentity.GetCurrent().IsSystem) return;

            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return;

                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return;

                string procName = "";
                try
                {
                    using (Process p = Process.GetProcessById((int)pid))
                    {
                        procName = p.ProcessName ?? "";
                    }
                }
                catch
                {
                    return;
                }

                if (!IsBrowserProcessName(procName)) return;

                // Never close SchoolFilter's own Hebrew block-screen tab (so students can click allowed sites)
                string winTitle = GetWindowTitleByHandle(hwnd);
                if (IsSchoolFilterBlockPageTitle(winTitle)) return;

                string activeUrl = null;
                bool isAddressBarFocused = false;
                AutomationElement selectedTabCloseBtn = null;

                try
                {
                    AutomationElement root = AutomationElement.FromHandle(hwnd);
                    if (root != null)
                    {
                        TreeWalker walker = TreeWalker.ControlViewWalker;
                        Queue<KeyValuePair<AutomationElement, int>> queue = new Queue<KeyValuePair<AutomationElement, int>>();
                        queue.Enqueue(new KeyValuePair<AutomationElement, int>(root, 0));
                        int visited = 0;

                        while (queue.Count > 0 && visited < 700)
                        {
                            KeyValuePair<AutomationElement, int> item = queue.Dequeue();
                            AutomationElement el = item.Key;
                            int depth = item.Value;
                            visited++;

                            try
                            {
                                ControlType ct = el.Current.ControlType;
                                if (ct == ControlType.Document) continue;

                                string cls = el.Current.ClassName ?? "";
                                if (string.Equals(cls, "Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase)) continue;

                                if (ct == ControlType.Edit && activeUrl == null)
                                {
                                    object vpObj;
                                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out vpObj))
                                    {
                                        ValuePattern vp = (ValuePattern)vpObj;
                                        string name = (el.Current.Name ?? "").ToLowerInvariant();
                                        string aid = (el.Current.AutomationId ?? "").ToLowerInvariant();
                                        string accessKey = (el.Current.AccessKey ?? "").ToLowerInvariant();
                                        string val = vp.Current.Value ?? "";

                                        bool looksLikeAddressBar =
                                            aid.Contains("urlbar") || aid.Contains("address") || aid.Contains("omnibox") || aid == "view_1022" ||
                                            name.Contains("address") || name.Contains("כתובת") || name.Contains("url") ||
                                            name.Contains("location") || name.Contains("search or enter") || name.Contains("חפש או הזן") ||
                                            accessKey.Contains("ctrl+l") || accessKey.Contains("alt+d") ||
                                            val.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("chrome://", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("edge://", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) ||
                                            val.StartsWith("127.", StringComparison.OrdinalIgnoreCase);

                                        if (looksLikeAddressBar && !string.IsNullOrEmpty(val))
                                        {
                                            activeUrl = val;
                                            isAddressBarFocused = el.Current.HasKeyboardFocus;
                                        }
                                    }
                                }
                                else if (ct == ControlType.TabItem && selectedTabCloseBtn == null)
                                {
                                    object spObj;
                                    if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out spObj))
                                    {
                                        SelectionItemPattern sp = (SelectionItemPattern)spObj;
                                        if (sp.Current.IsSelected)
                                        {
                                            selectedTabCloseBtn = FindCloseButtonInSelectedTab(el, walker);
                                        }
                                    }
                                }

                                if (activeUrl != null && selectedTabCloseBtn != null)
                                {
                                    break;
                                }

                                if (depth < 12)
                                {
                                    AutomationElement child = walker.GetFirstChild(el);
                                    while (child != null)
                                    {
                                        queue.Enqueue(new KeyValuePair<AutomationElement, int>(child, depth + 1));
                                        child = walker.GetNextSibling(child);
                                    }
                                }
                            }
                            catch {}
                        }
                    }
                }
                catch {}

                string blockedLabel;
                bool isLocalReason;
                if (!string.IsNullOrEmpty(activeUrl) &&
                    EvaluateBrowserUrlForBlock(activeUrl, blockLocalCode, isAddressBarFocused, out blockedLabel, out isLocalReason))
                {
                    if (CloseActiveBrowserTabOnly(hwnd, selectedTabCloseBtn))
                    {
                        TriggerPopupNotification(blockedLabel, isLocalReason ? "local" : "web");
                    }
                    return;
                }

                // Fallback title check on the foreground browser tab (catches fullscreen/unreadable offline games) — still closes ONLY the active tab!
                if (!string.IsNullOrEmpty(winTitle))
                {
                    bool confirmedAllowedWebSite = false;
                    if (!string.IsNullOrEmpty(activeUrl))
                    {
                        string checkU = activeUrl.Contains("://") ? activeUrl : ("https://" + activeUrl);
                        Uri u;
                        if (Uri.TryCreate(checkU, UriKind.Absolute, out u) && IsHostInCurrentWhitelist(u.Host))
                        {
                            confirmedAllowedWebSite = true;
                        }
                    }

                    if (!confirmedAllowedWebSite)
                    {
                        string lowerTitle = winTitle.ToLowerInvariant();
                        foreach (string kw in BrowserOfflineGameTitleKeywords)
                        {
                            if (lowerTitle.Contains(kw))
                            {
                                if (CloseActiveBrowserTabOnly(hwnd, selectedTabCloseBtn))
                                {
                                    TriggerPopupNotification("משחק/תוסף בדפדפן (" + winTitle + ")", "game");
                                }
                                return;
                            }
                        }
                    }
                }
            }
            catch {}
        }

        private static bool HasLoadedGameModule(Process p)
        {
            try
            {
                foreach (ProcessModule mod in p.Modules)
                {
                    string modName = (mod.ModuleName ?? "").ToLowerInvariant();
                    if (modName == "sdl2.dll" || modName == "sdl.dll" || modName == "sdl3.dll" ||
                        modName.Contains("pygame") || modName == "glfw3.dll" || modName == "raylib.dll" ||
                        modName == "openal32.dll" || modName == "unityplayer.dll" || modName == "nw.dll" ||
                        modName == "love.dll" || modName.StartsWith("sfml-graphics") || modName.StartsWith("alleg"))
                    {
                        return true;
                    }
                }
            }
            catch {}
            return false;
        }

        private static string MatchGameProcessSubstring(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string lower = text.ToLowerInvariant();
            foreach (string sub in BlockedGameProcessSubstrings)
            {
                if (lower.Contains(sub))
                {
                    if (sub == "asphalt" || sub == "gameloft" || sub == "a278ab0d") return "Asphalt / Gameloft";
                    return text;
                }
            }
            return null;
        }

        private static bool MatchesBlockedGameCompany(string companyName)
        {
            if (string.IsNullOrEmpty(companyName)) return false;
            string lower = companyName.ToLowerInvariant();
            foreach (string comp in BlockedGameCompanySubstrings)
            {
                if (lower.Contains(comp)) return true;
            }
            return false;
        }

        private static string DetectInstalledGameOrExtension(Process p, bool blockLocalCode, out bool isBrowserWindowOnly, out bool isLocalCodeBlock)
        {
            isBrowserWindowOnly = false;
            isLocalCodeBlock = false;
            string procName = p.ProcessName ?? "";
            if (string.IsNullOrEmpty(procName)) return null;

            string title = "";
            try { title = p.MainWindowTitle ?? ""; } catch {}
            string lowerTitle = title.ToLowerInvariant();

            // 1. Direct known game / emulator / unmanaged gaming browser process names
            string knownGameName;
            if (BlockedGameProcesses.TryGetValue(procName, out knownGameName))
            {
                return knownGameName;
            }

            // 1a. Substring match on process name (works in Session 0 SYSTEM even when MainWindowTitle or OpenProcess is unavailable!)
            if (!SafeNonGameProcesses.Contains(procName))
            {
                string subProcMatch = MatchGameProcessSubstring(procName);
                if (!string.IsNullOrEmpty(subProcMatch))
                {
                    return !string.IsNullOrEmpty(title) ? title : subProcMatch;
                }
            }

            // 1b. Local HTML Application & Script Hosts (must run BEFORE C:\Windows\ exclusion!)
            if (blockLocalCode)
            {
                if (string.Equals(procName, "mshta", StringComparison.OrdinalIgnoreCase))
                {
                    isLocalCodeBlock = true;
                    return "קובץ HTML מקומי (mshta / HTA)";
                }

                if (string.Equals(procName, "hh", StringComparison.OrdinalIgnoreCase))
                {
                    string hhCmd = GetProcessCommandLineCached(p).ToLowerInvariant();
                    if (!string.IsNullOrEmpty(hhCmd) && !hhCmd.Contains("\\windows\\help\\") &&
                        (hhCmd.Contains(".chm") || hhCmd.Contains("\\users\\") || hhCmd.Contains("file:")))
                    {
                        isLocalCodeBlock = true;
                        return "קובץ HTML ארוז (CHM)";
                    }
                }

                if (string.Equals(procName, "wscript", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "cscript", StringComparison.OrdinalIgnoreCase))
                {
                    string scrCmd = GetProcessCommandLineCached(p).ToLowerInvariant();
                    if (!string.IsNullOrEmpty(scrCmd) &&
                        (scrCmd.Contains("\\users\\") || scrCmd.Contains("\\desktop\\") ||
                         scrCmd.Contains("\\downloads\\") || scrCmd.Contains("\\documents\\") ||
                         scrCmd.Contains("\\temp\\") || scrCmd.Contains("d:\\") || scrCmd.Contains("e:\\") || scrCmd.Contains("f:\\")))
                    {
                        isLocalCodeBlock = true;
                        return "סקריפט מקומי (" + procName + ")";
                    }
                }

                if (string.Equals(procName, "caddy", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "nginx", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "httpd", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "miniserve", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(procName, "hfs", StringComparison.OrdinalIgnoreCase))
                {
                    isLocalCodeBlock = true;
                    return "שרת מקומי (" + procName + ")";
                }
            }

            // 2. Java-based games (Minecraft, LWJGL, libGDX, or any Java game window)
            if (string.Equals(procName, "javaw", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "java", StringComparison.OrdinalIgnoreCase))
            {
                if (lowerTitle.Contains("minecraft") ||
                    lowerTitle.Contains("lunar client") ||
                    lowerTitle.Contains("badlion") ||
                    lowerTitle.Contains("tlauncher") ||
                    lowerTitle.Contains("feather client") ||
                    lowerTitle.Contains("salwyrr") ||
                    lowerTitle.Contains("prism") ||
                    lowerTitle.Contains("optifine") ||
                    lowerTitle.Contains("forge") ||
                    lowerTitle.Contains("fabric"))
                {
                    return "Minecraft";
                }
                if (!string.IsNullOrEmpty(lowerTitle))
                {
                    foreach (string kw in GameWindowTitleKeywords)
                    {
                        if (lowerTitle.Contains(kw))
                        {
                            return "משחק Java (" + title + ")";
                        }
                    }
                }
                string javaCmd = GetProcessCommandLineCached(p).ToLowerInvariant();
                if (!string.IsNullOrEmpty(javaCmd) &&
                    (javaCmd.Contains("minecraft") || javaCmd.Contains("lwjgl") || javaCmd.Contains("libgdx") ||
                     javaCmd.Contains("tlauncher") || javaCmd.Contains("jmonkey")))
                {
                    return "משחק Java (" + (!string.IsNullOrEmpty(title) ? title : "Minecraft/Java") + ")";
                }
                return null;
            }

            // 2b. Python / Node / Deno / Bun / PHP / Ruby local games & local web servers
            if (string.Equals(procName, "python", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "pythonw", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "py", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "node", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "deno", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "bun", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "php", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "ruby", StringComparison.OrdinalIgnoreCase))
            {
                string rtCmd = GetProcessCommandLineCached(p).ToLowerInvariant();
                bool isPython = procName.StartsWith("py", StringComparison.OrdinalIgnoreCase);

                // Always block Python/Node games (even when blockLocalCode is off)
                if (!string.IsNullOrEmpty(lowerTitle))
                {
                    foreach (string kw in GameWindowTitleKeywords)
                    {
                        if (lowerTitle.Contains(kw))
                        {
                            return "משחק קוד (" + title + ")";
                        }
                    }
                }
                if (isPython && (rtCmd.Contains("pygame") || rtCmd.Contains("ursina") || rtCmd.Contains("pyglet") ||
                                 rtCmd.Contains("arcade") || HasLoadedGameModule(p)))
                {
                    return "משחק Python (" + (!string.IsNullOrEmpty(title) ? title : "Pygame") + ")";
                }

                // When blockLocalCode is enabled, block local HTTP servers & local GUI script apps
                if (blockLocalCode)
                {
                    if (!string.IsNullOrEmpty(rtCmd) &&
                        (rtCmd.Contains("http.server") || rtCmd.Contains("simplehttpserver") ||
                         rtCmd.Contains("live-server") || rtCmd.Contains("http-server") ||
                         rtCmd.Contains("flask") || rtCmd.Contains("uvicorn") ||
                         rtCmd.Contains("manage.py runserver") || rtCmd.Contains(" -s ") ||
                         rtCmd.Contains("vite") || rtCmd.Contains("webpack") ||
                         rtCmd.Contains("parcel") || rtCmd.Contains("npx serve") ||
                         rtCmd.Contains("-run -e httpd")))
                    {
                        isLocalCodeBlock = true;
                        return "שרת מקומי (" + procName + ")";
                    }

                    if (isPython && p.MainWindowHandle != IntPtr.Zero)
                    {
                        isLocalCodeBlock = true;
                        return "אפליקציית קוד מקומי (" + (!string.IsNullOrEmpty(title) ? title : procName) + ")";
                    }
                }
                return null;
            }

            // Special check for UWP container ApplicationFrameHost (gracefully close store/game frame)
            if (string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(lowerTitle))
                {
                    if (lowerTitle.Contains("חנות") || lowerTitle.Contains("microsoft store") ||
                        lowerTitle.Contains("asphalt") || lowerTitle.Contains("legends unite"))
                    {
                        isBrowserWindowOnly = true;
                        return "חלון חנות/משחק (" + title + ")";
                    }
                    foreach (string kw in GameWindowTitleKeywords)
                    {
                        if (lowerTitle.Contains(kw))
                        {
                            isBrowserWindowOnly = true;
                            return "חלון משחק (" + title + ")";
                        }
                    }
                }
                return null;
            }

            string exePath = GetProcessExecutablePath(p);
            if (!string.IsNullOrEmpty(exePath))
            {
                string lowerPath = exePath.ToLowerInvariant();
                string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
                if (!string.IsNullOrEmpty(winDir) && lowerPath.StartsWith(winDir + "\\") && !lowerPath.Contains("\\temp\\"))
                {
                    return null;
                }
                if (lowerPath.StartsWith(InstallDir.ToLowerInvariant()))
                {
                    return null;
                }

                // Removable USB drive executables blocked when blockLocalCode is enabled (prevents portable games/browsers/HTML apps from USB)
                if (blockLocalCode && IsRemovableDrivePath(exePath) &&
                    !procName.Equals("SchoolFilter_Setup", StringComparison.OrdinalIgnoreCase) &&
                    !procName.Equals("SchoolFilterCtl", StringComparison.OrdinalIgnoreCase))
                {
                    isLocalCodeBlock = true;
                    return "תוכנה מדיסק-און-קי (" + (!string.IsNullOrEmpty(title) ? title : procName) + ")";
                }

                // Microsoft Store (UWP / WindowsApps) game packages
                if (lowerPath.Contains("\\windowsapps\\"))
                {
                    // Whitelist safe built-in Windows utilities
                    if (lowerPath.Contains("\\microsoft.windowscalculator") ||
                        lowerPath.Contains("\\microsoft.screensketch") ||
                        lowerPath.Contains("\\microsoft.windowssnippingtool") ||
                        lowerPath.Contains("\\microsoft.paint") ||
                        lowerPath.Contains("\\microsoft.photos") ||
                        lowerPath.Contains("\\microsoft.windowsnotepad") ||
                        lowerPath.Contains("\\microsoft.windowsterminal") ||
                        lowerPath.Contains("\\microsoft.windowscamera") ||
                        lowerPath.Contains("\\microsoft.windowsaudiostudio") ||
                        lowerPath.Contains("\\microsoft.windows.soundrecorder") ||
                        lowerPath.Contains("\\microsoft.yourphone") ||
                        lowerPath.Contains("\\microsoft.ui.xaml") ||
                        lowerPath.Contains("\\microsoft.vclibs") ||
                        lowerPath.Contains("\\microsoft.net.native") ||
                        lowerPath.Contains("\\microsoft.office") ||
                        lowerPath.Contains("\\microsoft.whiteboard"))
                    {
                        return null;
                    }

                    if (lowerPath.Contains("\\microsoft.windowsstore") || procName.Equals("WinStore.App", StringComparison.OrdinalIgnoreCase))
                    {
                        return "חנות האפליקציות של מייקרוסופט (Microsoft Store)";
                    }

                    if (lowerPath.Contains("asphalt") ||
                        lowerPath.Contains("gameloft") ||
                        lowerPath.Contains("a278ab0d") || // Gameloft Store publisher ID
                        lowerPath.Contains("king.com") ||
                        lowerPath.Contains("fingersoft") ||
                        lowerPath.Contains("rovio") ||
                        lowerPath.Contains("supercell") ||
                        lowerPath.Contains("playrix") ||
                        lowerPath.Contains("electronicarts") ||
                        lowerPath.Contains("subwaysurfers") ||
                        lowerPath.Contains("hillclimb") ||
                        lowerPath.Contains("templerun") ||
                        lowerPath.Contains("fruitninja") ||
                        lowerPath.Contains(".minecraft") ||
                        lowerPath.Contains("roblox") ||
                        lowerPath.Contains("forza") ||
                        lowerPath.Contains("solitaire") ||
                        lowerPath.Contains("minesweeper") ||
                        lowerPath.Contains("mahjong") ||
                        lowerPath.Contains("xbox") ||
                        lowerPath.Contains("zynga") ||
                        lowerPath.Contains("miniclip") ||
                        lowerPath.Contains("outfit7") ||
                        lowerPath.Contains("kiloo") ||
                        lowerPath.Contains("sybo") ||
                        lowerPath.Contains("zeptolab") ||
                        lowerPath.Contains("mojang") ||
                        lowerPath.Contains("innersloth") ||
                        lowerPath.Contains("ubisoft") ||
                        lowerPath.Contains("activision") ||
                        lowerPath.Contains("epicgames") ||
                        lowerPath.Contains("riotgames") ||
                        lowerPath.Contains("mihoyo") ||
                        lowerPath.Contains("hoyoverse") ||
                        lowerPath.Contains("netease") ||
                        lowerPath.Contains("voodoo") ||
                        lowerPath.Contains("ketchapp") ||
                        lowerPath.Contains("halfbrick") ||
                        lowerPath.Contains("imangi") ||
                        lowerPath.Contains("playtika") ||
                        lowerPath.Contains("moonactive") ||
                        lowerPath.Contains("scopely") ||
                        lowerPath.Contains("crazygames") ||
                        lowerPath.Contains("poki") ||
                        lowerPath.Contains("sudoku") ||
                        lowerPath.Contains("chess") ||
                        lowerPath.Contains("arcade") ||
                        lowerPath.Contains("racing") ||
                        lowerPath.Contains("shooter") ||
                        lowerPath.Contains("zombie") ||
                        lowerPath.Contains("tycoon") ||
                        lowerPath.Contains("puzzle"))
                    {
                        return !string.IsNullOrEmpty(title) ? title : procName;
                    }
                }

                // Catch GDK / XboxGames / ModifiableWindowsApps / \\?\Volume{...}\ mounted games anywhere outside Windows & InstallDir
                if (!SafeNonGameProcesses.Contains(procName))
                {
                    string pathSubMatch = MatchGameProcessSubstring(lowerPath);
                    if (!string.IsNullOrEmpty(pathSubMatch))
                    {
                        return !string.IsNullOrEmpty(title) ? title : pathSubMatch;
                    }
                }

                // 3. Check FileVersionInfo OriginalFilename / InternalName / ProductName / CompanyName BEFORE SafeNonGameProcesses (catches games renamed to vlc.exe, python.exe, chrome.exe, etc.!)
                try
                {
                    FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
                    if (fvi != null)
                    {
                        string origName = Path.GetFileNameWithoutExtension(fvi.OriginalFilename ?? "");
                        if (!string.IsNullOrEmpty(origName))
                        {
                            if (BlockedGameProcesses.TryGetValue(origName, out knownGameName))
                            {
                                return knownGameName;
                            }
                            string origSub = MatchGameProcessSubstring(origName);
                            if (!string.IsNullOrEmpty(origSub))
                            {
                                return !string.IsNullOrEmpty(title) ? title : origSub;
                            }
                        }
                        string internalName = Path.GetFileNameWithoutExtension(fvi.InternalName ?? "");
                        if (!string.IsNullOrEmpty(internalName))
                        {
                            if (BlockedGameProcesses.TryGetValue(internalName, out knownGameName))
                            {
                                return knownGameName;
                            }
                            string intSub = MatchGameProcessSubstring(internalName);
                            if (!string.IsNullOrEmpty(intSub))
                            {
                                return !string.IsNullOrEmpty(title) ? title : intSub;
                            }
                        }
                        if (!SafeNonGameProcesses.Contains(procName))
                        {
                            string prodSub = MatchGameProcessSubstring(fvi.ProductName ?? "");
                            if (!string.IsNullOrEmpty(prodSub))
                            {
                                return !string.IsNullOrEmpty(fvi.ProductName) ? fvi.ProductName : prodSub;
                            }
                            if (MatchesBlockedGameCompany(fvi.CompanyName))
                            {
                                return !string.IsNullOrEmpty(fvi.ProductName) ? fvi.ProductName : (!string.IsNullOrEmpty(title) ? title : procName);
                            }
                        }
                    }
                }
                catch {}

                // 4. Unreal Engine *-Shipping.exe signature
                if (procName.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase) ||
                    lowerPath.EndsWith("-shipping.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrEmpty(title) ? title : procName;
                }

                // 5. Check executable directory for Game Engine / Game SDK DLLs BEFORE SafeNonGameProcesses
                // (so renaming a Unity/Steam game to vlc.exe or firefox.exe still gets caught!)
                try
                {
                    string exeDir = Path.GetDirectoryName(exePath);
                    if (!string.IsNullOrEmpty(exeDir) && Directory.Exists(exeDir))
                    {
                        if (Directory.Exists(Path.Combine(exeDir, procName + "_Data")) ||
                            Directory.Exists(Path.Combine(exeDir, "MonoBleedingEdge")) ||
                            Directory.Exists(Path.Combine(exeDir, @"Engine\Binaries")) ||
                            File.Exists(Path.Combine(exeDir, procName + ".pck")) ||
                            File.Exists(Path.Combine(exeDir, "data.pck")) ||
                            Directory.Exists(Path.Combine(exeDir, "pygame")) ||
                            File.Exists(Path.Combine(exeDir, "pygame.dll")))
                        {
                            return !string.IsNullOrEmpty(title) ? title : procName;
                        }

                        foreach (string sigFile in GameSignatureFiles)
                        {
                            if (File.Exists(Path.Combine(exeDir, sigFile)))
                            {
                                return !string.IsNullOrEmpty(title) ? title : procName;
                            }
                        }

                        if (p.MainWindowHandle != IntPtr.Zero &&
                            (File.Exists(Path.Combine(exeDir, "SDL2.dll")) ||
                             File.Exists(Path.Combine(exeDir, "SDL.dll")) ||
                             File.Exists(Path.Combine(exeDir, "d3dx9_43.dll")) ||
                             File.Exists(Path.Combine(exeDir, "xinput1_3.dll")) ||
                             File.Exists(Path.Combine(exeDir, "xinput1_4.dll")) ||
                             File.Exists(Path.Combine(exeDir, "physxloader.dll"))))
                        {
                            return !string.IsNullOrEmpty(title) ? title : procName;
                        }

                        // Packaged local HTML apps (Electron / NW.js / WebView2 / CEF / Tauri wrappers outside Program Files)
                        if (blockLocalCode &&
                            !SafeNonGameProcesses.Contains(procName) &&
                            !lowerPath.Contains("\\program files\\") &&
                            !lowerPath.Contains("\\program files (x86)\\"))
                        {
                            if (File.Exists(Path.Combine(exeDir, @"resources\app.asar")) ||
                                File.Exists(Path.Combine(exeDir, @"resources\app\index.html")) ||
                                File.Exists(Path.Combine(exeDir, "index.html")) ||
                                File.Exists(Path.Combine(exeDir, "WebView2Loader.dll")) ||
                                File.Exists(Path.Combine(exeDir, "libcef.dll")))
                            {
                                isLocalCodeBlock = true;
                                return "אפליקציית HTML מקומית (" + (!string.IsNullOrEmpty(title) ? title : procName) + ")";
                            }
                        }
                    }
                }
                catch {}

                // 6. Game folder path keywords (\Games\, \משחקים\, \SteamApps\, etc.)
                foreach (string folderKw in GameFolderKeywords)
                {
                    if (lowerPath.Contains(folderKw))
                    {
                        return !string.IsNullOrEmpty(title) ? title : procName;
                    }
                }

                // 6b. Portable browsers launched from Downloads/Desktop/Temp (bypass enterprise policies)
                if (blockLocalCode && IsBrowserProcessName(procName) &&
                    (lowerPath.Contains("\\downloads\\") || lowerPath.Contains("\\desktop\\") ||
                     lowerPath.Contains("\\temp\\") || lowerPath.Contains("\\documents\\")))
                {
                    isLocalCodeBlock = true;
                    return "דפדפן נייד לא מורשה (" + procName + ")";
                }

                // 6c. Unknown custom GUI executables launched from Downloads/Desktop/Documents/Temp when blockLocalCode is enabled
                if (blockLocalCode &&
                    !SafeNonGameProcesses.Contains(procName) &&
                    p.MainWindowHandle != IntPtr.Zero &&
                    (lowerPath.Contains("\\downloads\\") || lowerPath.Contains("\\desktop\\") ||
                     lowerPath.Contains("\\temp\\") || lowerPath.Contains("\\documents\\")))
                {
                    isLocalCodeBlock = true;
                    return "הרצת קובץ מקומי לא מורשה (" + (!string.IsNullOrEmpty(title) ? title : procName) + ")";
                }
            }

            // 7. Check browsers for bypass command-line flags (--app=file://, --load-extension).
            // Normal browser tabs (games, non-whitelisted sites, local HTML) are NEVER closed via WM_CLOSE here;
            // EnforceBrowserActiveTabLocalCodeBlock closes ONLY the single blocked tab while preserving study tabs.
            if (string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "brave", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "opera", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(procName, "firefox", StringComparison.OrdinalIgnoreCase))
            {
                if (blockLocalCode)
                {
                    string browserCmd = GetProcessCommandLineCached(p).ToLowerInvariant();
                    if (!string.IsNullOrEmpty(browserCmd) &&
                        (browserCmd.Contains("--load-extension") ||
                         browserCmd.Contains("--disable-extensions-except") ||
                         browserCmd.Contains("--app=file:") ||
                         browserCmd.Contains("--app=data:") ||
                         browserCmd.Contains("--app=http://localhost") ||
                         browserCmd.Contains("--app=http://127.")))
                    {
                        isLocalCodeBlock = true;
                        isBrowserWindowOnly = (p.MainWindowHandle != IntPtr.Zero);
                        return "הרצת אפליקציית HTML / תוסף בדפדפן (" + procName + ")";
                    }
                }
                return null;
            }

            // 8. Whitelisted system, study, office, or school processes (verified above not to be renamed games)
            if (SafeNonGameProcesses.Contains(procName))
            {
                return null;
            }

            // 9. Check window title of any desktop / UWP process against known game titles
            if (!string.IsNullOrEmpty(lowerTitle))
            {
                foreach (string kw in GameWindowTitleKeywords)
                {
                    if (lowerTitle.Contains(kw))
                    {
                        return "משחק (" + title + ")";
                    }
                }
            }

            // 10. Check loaded modules of any unknown visible GUI window for game engines
            if (p.MainWindowHandle != IntPtr.Zero && HasLoadedGameModule(p))
            {
                return "משחק (" + (!string.IsNullOrEmpty(title) ? title : procName) + ")";
            }

            return null;
        }

        private static void RecordOrShowKilledGame(string gameDisplayName)
        {
            RecordOrShowKilledGame(gameDisplayName, "game");
        }

        private static void RecordOrShowKilledGame(string gameDisplayName, string mode)
        {
            string safeMode = (mode == "local") ? "local" : "game";
            if (WindowsIdentity.GetCurrent().IsSystem)
            {
                try
                {
                    if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir);
                    long nowSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    File.WriteAllText(LastKilledGameFilePath, nowSec.ToString() + "|" + safeMode + "|" + gameDisplayName, Encoding.UTF8);
                }
                catch {}
            }
            else
            {
                TriggerPopupNotification(gameDisplayName, safeMode);
            }
        }

        private static void CheckAndNotifySystemKilledGame()
        {
            if (WindowsIdentity.GetCurrent().IsSystem) return;
            try
            {
                if (File.Exists(LastKilledGameFilePath))
                {
                    string raw = File.ReadAllText(LastKilledGameFilePath, Encoding.UTF8).Trim();
                    if (!string.IsNullOrEmpty(raw) && !string.Equals(raw, LastSeenKilledGameToken, StringComparison.Ordinal))
                    {
                        LastSeenKilledGameToken = raw;
                        string killedGame = raw;
                        string notifyMode = "game";
                        int pipeIdx = raw.IndexOf('|');
                        if (pipeIdx > 0)
                        {
                            long eventSec;
                            long nowSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                            if (long.TryParse(raw.Substring(0, pipeIdx), out eventSec))
                            {
                                // Only notify if blocked within the last 15 seconds
                                if (Math.Abs(nowSec - eventSec) > 15) return;
                            }
                            string rest = raw.Substring(pipeIdx + 1).Trim();
                            if (rest.StartsWith("local|", StringComparison.OrdinalIgnoreCase))
                            {
                                notifyMode = "local";
                                killedGame = rest.Substring(6).Trim();
                            }
                            else if (rest.StartsWith("game|", StringComparison.OrdinalIgnoreCase))
                            {
                                notifyMode = "game";
                                killedGame = rest.Substring(5).Trim();
                            }
                            else
                            {
                                killedGame = rest;
                            }
                        }
                        if (!string.IsNullOrEmpty(killedGame))
                        {
                            TriggerPopupNotification(killedGame, notifyMode);
                        }
                    }
                }
            }
            catch {}
        }

        private static void EnforceVisibleGameWindows()
        {
            if (WindowsIdentity.GetCurrent().IsSystem) return;
            try
            {
                EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
                {
                    try
                    {
                        if (!IsWindowVisible(hwnd)) return true;
                        string winTitle = GetWindowTitleByHandle(hwnd);
                        if (string.IsNullOrEmpty(winTitle)) return true;

                        uint pid;
                        GetWindowThreadProcessId(hwnd, out pid);
                        if (pid <= 4) return true;

                        string procName = "";
                        try
                        {
                            using (Process p = Process.GetProcessById((int)pid))
                            {
                                procName = p.ProcessName ?? "";
                            }
                        }
                        catch { return true; }

                        if (string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                        {
                            string lowerTitle = winTitle.ToLowerInvariant();
                            bool match = lowerTitle.Contains("חנות") || lowerTitle.Contains("microsoft store") ||
                                         lowerTitle.Contains("asphalt") || lowerTitle.Contains("legends unite");
                            if (!match)
                            {
                                foreach (string kw in GameWindowTitleKeywords)
                                {
                                    if (lowerTitle.Contains(kw))
                                    {
                                        match = true;
                                        break;
                                    }
                                }
                            }
                            if (match)
                            {
                                // Also terminate the hosted UWP child process (fullscreen DirectX/GDK games like Asphalt often ignore WM_CLOSE on ApplicationFrameHost)
                                try
                                {
                                    List<uint> childPids = new List<uint>();
                                    EnumChildWindows(hwnd, delegate(IntPtr childHwnd, IntPtr childParam)
                                    {
                                        uint cPid;
                                        GetWindowThreadProcessId(childHwnd, out cPid);
                                        if (cPid > 4 && cPid != pid && !childPids.Contains(cPid))
                                        {
                                            childPids.Add(cPid);
                                        }
                                        return true;
                                    }, IntPtr.Zero);

                                    foreach (uint cPid in childPids)
                                    {
                                        try
                                        {
                                            using (Process cp = Process.GetProcessById((int)cPid))
                                            {
                                                string cName = cp.ProcessName ?? "";
                                                if (!SafeNonGameProcesses.Contains(cName))
                                                {
                                                    try { cp.Kill(); } catch {}
                                                }
                                            }
                                        }
                                        catch {}
                                    }
                                }
                                catch {}

                                PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                                RecordOrShowKilledGame("חלון חנות/משחק (" + winTitle + ")", "game");
                            }
                        }
                    }
                    catch {}
                    return true;
                }, IntPtr.Zero);
            }
            catch {}
        }

        private static bool IsSafeDedicatedGameFolder(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath)) return false;
            try
            {
                string trimmed = dirPath.Trim().TrimEnd('\\', '/');
                if (trimmed.Length < 4) return false;
                if (trimmed.StartsWith("\\\\?\\", StringComparison.OrdinalIgnoreCase)) return false;

                string full = Path.GetFullPath(trimmed).TrimEnd('\\');
                string lower = full.ToLowerInvariant();
                if (lower.Length <= 3) return false; // Drive root like C:

                string winDir = (Environment.GetFolderPath(Environment.SpecialFolder.Windows) ?? @"C:\Windows").TrimEnd('\\').ToLowerInvariant();
                string pf = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) ?? @"C:\Program Files").TrimEnd('\\').ToLowerInvariant();
                string pfx86 = (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) ?? @"C:\Program Files (x86)").TrimEnd('\\').ToLowerInvariant();
                string progData = (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) ?? @"C:\ProgramData").TrimEnd('\\').ToLowerInvariant();
                string installLower = (InstallDir ?? @"C:\Program Files\SchoolFilter").TrimEnd('\\').ToLowerInvariant();
                string defaultInstallLower = Path.Combine(pf, "schoolfilter").ToLowerInvariant();

                if (lower == winDir || lower.StartsWith(winDir + "\\")) return false;
                if (lower == pf || lower == pfx86 || lower == progData) return false;
                if (lower == installLower || lower.StartsWith(installLower + "\\")) return false;
                if (lower == defaultInstallLower || lower.StartsWith(defaultInstallLower + "\\")) return false;
                if (lower.StartsWith(pf + "\\windowsapps") && lower.IndexOf('\\', pf.Length + 13) < 0) return false;
                if (lower == @"c:\users" || lower == @"c:\users\public") return false;

                // Protect user profile root and standard user shell folders
                string[] parts = lower.Split('\\');
                if (parts.Length >= 3 && parts[0].EndsWith(":") && parts[1] == "users")
                {
                    if (parts.Length == 3) return false; // C:\Users\<user>
                    if (parts.Length == 4)
                    {
                        string sub = parts[3];
                        if (sub == "desktop" || sub == "downloads" || sub == "documents" ||
                            sub == "pictures" || sub == "videos" || sub == "music" ||
                            sub == "appdata" || sub == "favorites" || sub == "links" || sub == "contacts")
                        {
                            return false;
                        }
                    }
                    if (parts.Length == 5 && parts[3] == "appdata")
                    {
                        if (parts[4] == "local" || parts[4] == "roaming" || parts[4] == "locallow") return false;
                    }
                    if (parts.Length == 6 && parts[3] == "appdata" &&
                        (parts[5] == "temp" || parts[5] == "programs" || parts[5] == "microsoft"))
                    {
                        return false;
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsRemovableGameAppxPackage(string pkgName, string publisher, string displayName)
        {
            string cleanName = (pkgName ?? "").Trim();
            if (string.IsNullOrEmpty(cleanName)) return false;

            foreach (string safePrefix in SafeNonGameAppxPrefixes)
            {
                if (cleanName.StartsWith(safePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            string combined = (cleanName + " " + (publisher ?? "") + " " + (displayName ?? "")).ToLowerInvariant();
            foreach (string kw in GameAppxKeywords)
            {
                if (combined.Contains(kw))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsRemovableWin32Game(string displayName, string publisher, string installLocation)
        {
            string cleanDisplay = (displayName ?? "").Trim();
            if (string.IsNullOrEmpty(cleanDisplay)) return false;

            string combined = (cleanDisplay + " " + (publisher ?? "") + " " + (installLocation ?? "")).ToLowerInvariant();
            foreach (string safeKw in SafeNonGameWin32Keywords)
            {
                if (combined.Contains(safeKw))
                {
                    return false;
                }
            }

            foreach (string gameKw in GameWin32Keywords)
            {
                if (combined.Contains(gameKw))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsSafePortableGamePathToDelete(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            try
            {
                string lower = exePath.ToLowerInvariant();
                if (!(lower.Contains("\\downloads\\") || lower.Contains("\\desktop\\") ||
                      lower.Contains("\\documents\\") || lower.Contains("\\temp\\")))
                {
                    return false;
                }
                string fileNameNoExt = Path.GetFileNameWithoutExtension(exePath) ?? "";
                if (string.IsNullOrEmpty(fileNameNoExt) || SafeNonGameProcesses.Contains(fileNameNoExt))
                {
                    return false;
                }
                string lowerName = fileNameNoExt.ToLowerInvariant();
                if (lowerName == "java" || lowerName == "javaw" || lowerName == "py" ||
                    lowerName == "python" || lowerName == "pythonw" || lowerName == "node" ||
                    lowerName == "deno" || lowerName == "bun" || lowerName == "php" ||
                    lowerName == "ruby" || lowerName == "mshta" || lowerName == "wscript" ||
                    lowerName == "cscript" || lowerName == "hh")
                {
                    return false;
                }
                return File.Exists(exePath);
            }
            catch
            {
                return false;
            }
        }

        private static void KillProcessesInDirectory(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath)) return;
            string normDir = dirPath.TrimEnd('\\').ToLowerInvariant() + "\\";
            int myPid = Process.GetCurrentProcess().Id;
            Process[] procs = null;
            try
            {
                procs = Process.GetProcesses();
                foreach (Process p in procs)
                {
                    try
                    {
                        if (p.Id <= 4 || p.Id == myPid) continue;
                        string pPath = GetProcessExecutablePath(p);
                        if (!string.IsNullOrEmpty(pPath) && pPath.ToLowerInvariant().StartsWith(normDir))
                        {
                            try { p.Kill(); p.WaitForExit(1000); } catch {}
                        }
                    }
                    catch {}
                    finally
                    {
                        try { p.Dispose(); } catch {}
                    }
                }
            }
            catch {}
        }

        private static string RunEncodedPowerShell(string script, int timeoutMs)
        {
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process p = Process.Start(psi))
                {
                    if (p == null) return "";
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(timeoutMs);
                    return output ?? "";
                }
            }
            catch
            {
                return "";
            }
        }

        private static bool ExtractExecutableAndArgs(string cmdLine, out string exePath, out string args)
        {
            exePath = "";
            args = "";
            if (string.IsNullOrEmpty(cmdLine)) return false;
            string trimmed = cmdLine.Trim();
            if (trimmed.StartsWith("\""))
            {
                int endQuote = trimmed.IndexOf('"', 1);
                if (endQuote > 1)
                {
                    exePath = trimmed.Substring(1, endQuote - 1).Trim();
                    args = (endQuote + 1 < trimmed.Length) ? trimmed.Substring(endQuote + 1).Trim() : "";
                    return !string.IsNullOrEmpty(exePath);
                }
            }
            int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeIdx > 0)
            {
                int splitAt = exeIdx + 4;
                exePath = trimmed.Substring(0, splitAt).Trim();
                args = (splitAt < trimmed.Length) ? trimmed.Substring(splitAt).Trim() : "";
                return !string.IsNullOrEmpty(exePath);
            }
            return false;
        }

        private static void TriggerInstalledGameUninstallSweepAsync(bool forceImmediate)
        {
            if (!IsAdministrator()) return;
            DateTime nowUtc = DateTime.UtcNow;
            if (!forceImmediate && (nowUtc - LastGameUninstallSweepUtc).TotalSeconds < 20.0)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref IsGameUninstallSweepRunning, 1, 0) != 0)
            {
                return;
            }

            LastGameUninstallSweepUtc = nowUtc;
            Thread t = new Thread(() =>
            {
                try
                {
                    PurgeInstalledGamesNow();
                }
                catch {}
                finally
                {
                    LastGameUninstallSweepUtc = DateTime.UtcNow;
                    Interlocked.Exchange(ref IsGameUninstallSweepRunning, 0);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private static void PurgeInstalledGamesNow()
        {
            if (!IsAdministrator()) return;
            List<string> removedGames = new List<string>();

            // Phase 1: Uninstall Microsoft Store / UWP / GDK game packages (including Asphalt 8/9/Legends Unite, Roblox, Candy Crush, etc.)
            try
            {
                string enumScript =
                    "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                    "Get-AppxPackage -AllUsers | ForEach-Object {\r\n" +
                    "    $dn = ''\r\n" +
                    "    if ($_.InstallLocation -and (Test-Path (Join-Path $_.InstallLocation 'AppxManifest.xml'))) {\r\n" +
                    "        try {\r\n" +
                    "            [xml]$m = Get-Content (Join-Path $_.InstallLocation 'AppxManifest.xml') -Raw\r\n" +
                    "            $dn = [string]$m.Package.Properties.DisplayName\r\n" +
                    "        } catch {}\r\n" +
                    "    }\r\n" +
                    "    \"$($_.Name)`t$($_.PackageFullName)`t$($_.Publisher)`t$($_.InstallLocation)`t$dn\"\r\n" +
                    "}\r\n";

                string listOut = RunEncodedPowerShell(enumScript, 20000);
                if (!string.IsNullOrEmpty(listOut))
                {
                    string[] lines = listOut.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string line in lines)
                    {
                        string[] cols = line.Split('\t');
                        if (cols.Length < 2) continue;
                        string pkgName = cols[0].Trim();
                        string pkgFullName = cols[1].Trim();
                        string publisher = (cols.Length > 2) ? cols[2].Trim() : "";
                        string installLoc = (cols.Length > 3) ? cols[3].Trim() : "";
                        string dispName = (cols.Length > 4) ? cols[4].Trim() : "";

                        if (!IsRemovableGameAppxPackage(pkgName, publisher, dispName)) continue;

                        if (!string.IsNullOrEmpty(installLoc))
                        {
                            KillProcessesInDirectory(installLoc);
                        }

                        string safeFull = pkgFullName.Replace("'", "''");
                        string safePkg = pkgName.Replace("'", "''");
                        string removeScript =
                            "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
                            "Remove-AppxPackage -Package '" + safeFull + "' -AllUsers\r\n" +
                            "Remove-AppxPackage -Package '" + safeFull + "'\r\n" +
                            "Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq '" + safePkg + "' } | ForEach-Object { Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName }\r\n";
                        RunEncodedPowerShell(removeScript, 25000);

                        if (!string.IsNullOrEmpty(installLoc) && IsSafeDedicatedGameFolder(installLoc) && Directory.Exists(installLoc))
                        {
                            TryForceDeleteDirectory(installLoc);
                        }

                        string label = (!string.IsNullOrEmpty(dispName) && !dispName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                            ? dispName
                            : pkgName;
                        if (!removedGames.Contains(label)) removedGames.Add(label);
                    }
                }
            }
            catch {}

            // Phase 2: Uninstall Win32 & per-user installed games listed in Uninstall registry hives
            try
            {
                List<KeyValuePair<RegistryKey, string>> uninstallRoots = new List<KeyValuePair<RegistryKey, string>>();
                uninstallRoots.Add(new KeyValuePair<RegistryKey, string>(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"));
                uninstallRoots.Add(new KeyValuePair<RegistryKey, string>(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"));

                try
                {
                    foreach (string sid in Registry.Users.GetSubKeyNames())
                    {
                        if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                            !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                        {
                            uninstallRoots.Add(new KeyValuePair<RegistryKey, string>(Registry.Users, sid + @"\Software\Microsoft\Windows\CurrentVersion\Uninstall"));
                        }
                    }
                }
                catch {}

                foreach (KeyValuePair<RegistryKey, string> rootPair in uninstallRoots)
                {
                    try
                    {
                        using (RegistryKey uRoot = rootPair.Key.OpenSubKey(rootPair.Value, true))
                        {
                            if (uRoot == null) continue;
                            foreach (string subName in uRoot.GetSubKeyNames())
                            {
                                try
                                {
                                    string displayName = "";
                                    string publisher = "";
                                    string installLocation = "";
                                    string quietUninstall = "";
                                    string uninstallStr = "";

                                    using (RegistryKey appKey = uRoot.OpenSubKey(subName, false))
                                    {
                                        if (appKey == null) continue;
                                        displayName = (appKey.GetValue("DisplayName") as string) ?? "";
                                        publisher = (appKey.GetValue("Publisher") as string) ?? "";
                                        installLocation = (appKey.GetValue("InstallLocation") as string) ?? "";
                                        quietUninstall = (appKey.GetValue("QuietUninstallString") as string) ?? "";
                                        uninstallStr = (appKey.GetValue("UninstallString") as string) ?? "";
                                    }

                                    if (!IsRemovableWin32Game(displayName, publisher, installLocation)) continue;

                                    if (!string.IsNullOrEmpty(installLocation))
                                    {
                                        KillProcessesInDirectory(installLocation);
                                    }

                                    string uninstExe = "";
                                    string uninstArgs = "";
                                    bool canRunSilent = false;

                                    Match msiMatch = Regex.Match(uninstallStr + " " + quietUninstall, "\\{[0-9A-Fa-f\\-]{36}\\}");
                                    if (msiMatch.Success && (uninstallStr + " " + quietUninstall).IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        uninstExe = "msiexec.exe";
                                        uninstArgs = "/X" + msiMatch.Value + " /qn /norestart";
                                        canRunSilent = true;
                                    }
                                    else if (!string.IsNullOrEmpty(quietUninstall) && ExtractExecutableAndArgs(quietUninstall, out uninstExe, out uninstArgs))
                                    {
                                        canRunSilent = File.Exists(uninstExe);
                                    }
                                    else if (!string.IsNullOrEmpty(uninstallStr) && ExtractExecutableAndArgs(uninstallStr, out uninstExe, out uninstArgs))
                                    {
                                        string lowerExe = uninstExe.ToLowerInvariant();
                                        if (File.Exists(uninstExe) && (lowerExe.Contains("unins0") || File.Exists(Path.Combine(Path.GetDirectoryName(uninstExe) ?? "", "unins000.dat"))))
                                        {
                                            uninstArgs = (uninstArgs + " /VERYSILENT /SUPPRESSMSGBOXES /NORESTART").Trim();
                                            canRunSilent = true;
                                        }
                                    }

                                    if (canRunSilent && !string.IsNullOrEmpty(uninstExe))
                                    {
                                        try
                                        {
                                            ProcessStartInfo psi = new ProcessStartInfo(uninstExe, uninstArgs)
                                            {
                                                CreateNoWindow = true,
                                                UseShellExecute = false,
                                                WindowStyle = ProcessWindowStyle.Hidden
                                            };
                                            using (Process up = Process.Start(psi))
                                            {
                                                if (up != null) up.WaitForExit(10000);
                                            }
                                        }
                                        catch {}
                                    }

                                    if (!string.IsNullOrEmpty(installLocation) && IsSafeDedicatedGameFolder(installLocation) && Directory.Exists(installLocation))
                                    {
                                        KillProcessesInDirectory(installLocation);
                                        TryForceDeleteDirectory(installLocation);
                                    }
                                    else if (!string.IsNullOrEmpty(uninstExe))
                                    {
                                        string uDir = Path.GetDirectoryName(uninstExe) ?? "";
                                        if (IsSafeDedicatedGameFolder(uDir) && Directory.Exists(uDir))
                                        {
                                            KillProcessesInDirectory(uDir);
                                            TryForceDeleteDirectory(uDir);
                                        }
                                    }

                                    try { uRoot.DeleteSubKeyTree(subName, false); } catch {}
                                    if (!removedGames.Contains(displayName)) removedGames.Add(displayName);
                                }
                                catch {}
                            }
                        }
                    }
                    catch {}
                }
            }
            catch {}

            // Phase 3: Remove unregistered per-user & machine game folders (Roblox, Minecraft, TLauncher, FiveM, XboxGames, Opera GX, etc.)
            try
            {
                List<string> candidateDirs = new List<string>();
                string usersDir = @"C:\Users";
                if (Directory.Exists(usersDir))
                {
                    foreach (string userDir in Directory.GetDirectories(usersDir))
                    {
                        string[] userRelPaths = new string[]
                        {
                            @"AppData\Local\Roblox",
                            @"AppData\Roaming\.minecraft",
                            @"AppData\Roaming\.tlauncher",
                            @"AppData\Roaming\TLauncher",
                            @"AppData\Roaming\PrismLauncher",
                            @"AppData\Roaming\MultiMC",
                            @"AppData\Roaming\Badlion Client",
                            @"AppData\Roaming\lunarclient",
                            @".lunarclient",
                            @"AppData\Local\osu!",
                            @"AppData\Local\FiveM",
                            @"AppData\Local\Overwolf",
                            @"AppData\Local\itch",
                            @"AppData\Roaming\itch",
                            @"AppData\Roaming\ModrinthApp",
                            @"AppData\Roaming\CurseForge",
                            @"AppData\Local\Programs\Opera GX",
                            @"AppData\Local\Programs\turbowarp-desktop"
                        };
                        foreach (string rel in userRelPaths)
                        {
                            candidateDirs.Add(Path.Combine(userDir, rel));
                        }
                    }
                }

                if (Directory.Exists(@"C:\XboxGames"))
                {
                    foreach (string sub in Directory.GetDirectories(@"C:\XboxGames"))
                    {
                        candidateDirs.Add(sub);
                    }
                }
                candidateDirs.Add(@"C:\Games");
                candidateDirs.Add(@"C:\משחקים");
                candidateDirs.Add(@"C:\Riot Games");
                candidateDirs.Add(@"C:\LDPlayer");

                foreach (string dir in candidateDirs)
                {
                    try
                    {
                        if (!Directory.Exists(dir) || !IsSafeDedicatedGameFolder(dir)) continue;
                        KillProcessesInDirectory(dir);
                        if (TryForceDeleteDirectory(dir))
                        {
                            string folderLabel = Path.GetFileName(dir);
                            if (!removedGames.Contains(folderLabel)) removedGames.Add(folderLabel);
                        }
                    }
                    catch {}
                }
            }
            catch {}

            // Phase 4: Clean Desktop & Start Menu game shortcuts
            try
            {
                List<string> shortcutDirs = new List<string>();
                shortcutDirs.Add(@"C:\Users\Public\Desktop");
                shortcutDirs.Add(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs");
                if (Directory.Exists(@"C:\Users"))
                {
                    foreach (string userDir in Directory.GetDirectories(@"C:\Users"))
                    {
                        shortcutDirs.Add(Path.Combine(userDir, "Desktop"));
                        shortcutDirs.Add(Path.Combine(userDir, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs"));
                    }
                }

                List<string> dirsToScan = new List<string>();
                foreach (string sd in shortcutDirs)
                {
                    if (!Directory.Exists(sd)) continue;
                    dirsToScan.Add(sd);
                    try
                    {
                        foreach (string sub in Directory.GetDirectories(sd))
                        {
                            dirsToScan.Add(sub);
                        }
                    }
                    catch {}
                }

                foreach (string d in dirsToScan)
                {
                    try
                    {
                        foreach (string f in Directory.GetFiles(d))
                        {
                            string ext = Path.GetExtension(f).ToLowerInvariant();
                            if (ext != ".lnk" && ext != ".url") continue;
                            string baseName = (Path.GetFileNameWithoutExtension(f) ?? "").ToLowerInvariant();
                            if (string.IsNullOrEmpty(baseName) || baseName.Contains("schoolfilter")) continue;

                            bool isGameShortcut = false;
                            foreach (string kw in GameShortcutKeywords)
                            {
                                if (kw == "xbox")
                                {
                                    if (baseName == "xbox" || baseName.StartsWith("xbox ") || baseName.Contains("xbox app") || baseName.Contains("xbox gaming"))
                                    {
                                        isGameShortcut = true;
                                        break;
                                    }
                                }
                                else if (baseName.Contains(kw))
                                {
                                    isGameShortcut = true;
                                    break;
                                }
                            }
                            if (isGameShortcut)
                            {
                                TryForceDeleteFile(f);
                            }
                        }
                    }
                    catch {}
                }
            }
            catch {}

            if (removedGames.Count > 0)
            {
                RecordOrShowKilledGame("המשחק " + removedGames[0] + " הוסר מהמחשב");
            }
        }

        private static void EnforceInstalledGameBlock(bool blockLocalCode)
        {
            try
            {
                int currentPid = Process.GetCurrentProcess().Id;
                Process[] allProcs = Process.GetProcesses();
                bool killedStandaloneGame = false;
                foreach (Process p in allProcs)
                {
                    try
                    {
                        if (p.Id <= 4 || p.Id == currentPid) continue;

                        bool isBrowserWindowOnly;
                        bool isLocalCodeBlock;
                        string gameDisplayName = DetectInstalledGameOrExtension(p, blockLocalCode, out isBrowserWindowOnly, out isLocalCodeBlock);

                        if (!string.IsNullOrEmpty(gameDisplayName))
                        {
                            string capturedExePath = GetProcessExecutablePath(p);
                            if (isBrowserWindowOnly && p.MainWindowHandle != IntPtr.Zero)
                            {
                                PostMessage(p.MainWindowHandle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                            }
                            else
                            {
                                try
                                {
                                    p.Kill();
                                }
                                catch
                                {
                                    try
                                    {
                                        ProcessStartInfo tkPsi = new ProcessStartInfo("taskkill.exe", "/F /T /PID " + p.Id)
                                        {
                                            CreateNoWindow = true,
                                            UseShellExecute = false,
                                            WindowStyle = ProcessWindowStyle.Hidden
                                        };
                                        using (Process tk = Process.Start(tkPsi))
                                        {
                                            if (tk != null) tk.WaitForExit(1000);
                                        }
                                    }
                                    catch {}
                                }

                                if (!isLocalCodeBlock)
                                {
                                    killedStandaloneGame = true;
                                    if (IsSafePortableGamePathToDelete(capturedExePath))
                                    {
                                        Thread.Sleep(250);
                                        TryForceDeleteFile(capturedExePath);
                                        string parentDir = Path.GetDirectoryName(capturedExePath) ?? "";
                                        if (IsSafeDedicatedGameFolder(parentDir))
                                        {
                                            string lowerParent = parentDir.ToLowerInvariant();
                                            bool looksLikeGameDir = !string.IsNullOrEmpty(MatchGameProcessSubstring(Path.GetFileName(parentDir)));
                                            if (!looksLikeGameDir)
                                            {
                                                foreach (string gfk in GameFolderKeywords)
                                                {
                                                    if (lowerParent.Contains(gfk)) { looksLikeGameDir = true; break; }
                                                }
                                            }
                                            if (!looksLikeGameDir)
                                            {
                                                foreach (string sig in GameSignatureFiles)
                                                {
                                                    if (File.Exists(Path.Combine(parentDir, sig))) { looksLikeGameDir = true; break; }
                                                }
                                            }
                                            if (!looksLikeGameDir && Directory.Exists(Path.Combine(parentDir, "MonoBleedingEdge")))
                                            {
                                                looksLikeGameDir = true;
                                            }
                                            if (looksLikeGameDir)
                                            {
                                                TryForceDeleteDirectory(parentDir);
                                            }
                                        }
                                    }
                                }
                            }
                            RecordOrShowKilledGame(gameDisplayName, isLocalCodeBlock ? "local" : "game");
                        }
                    }
                    catch {}
                    finally
                    {
                        try { p.Dispose(); } catch {}
                    }
                }

                if (killedStandaloneGame && IsAdministrator())
                {
                    TriggerInstalledGameUninstallSweepAsync(false);
                }

                EnforceVisibleGameWindows();
            }
            catch {}
        }

        private static string ExtractDomainFromHttpRequest(string req, out bool isDirectInfoPage)
        {
            isDirectInfoPage = false;
            if (string.IsNullOrEmpty(req)) return "";

            try
            {
                string[] lines = req.Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length == 0) return "";

                string firstLine = lines[0];
                if (firstLine.StartsWith("CONNECT ", StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts = firstLine.Split(' ');
                    if (parts.Length >= 2)
                    {
                        string hostPort = parts[1].Trim();
                        int colonIdx = hostPort.LastIndexOf(':');
                        if (colonIdx > 0)
                        {
                            string h = hostPort.Substring(0, colonIdx);
                            string pStr = hostPort.Substring(colonIdx + 1);
                            if ((h == "127.0.0.1" || h == "localhost") && pStr != "9999" && pStr != "9998")
                            {
                                return hostPort;
                            }
                            return h;
                        }
                        return hostPort;
                    }
                }

                if (firstLine.StartsWith("GET /", StringComparison.OrdinalIgnoreCase))
                {
                    isDirectInfoPage = true;
                    int siteIdx = firstLine.IndexOf("site=", StringComparison.OrdinalIgnoreCase);
                    if (siteIdx > 0)
                    {
                        string rest = firstLine.Substring(siteIdx + 5);
                        int endIdx = rest.IndexOfAny(new char[] { ' ', '&', '#' });
                        string rawSite = (endIdx > 0) ? rest.Substring(0, endIdx) : rest;
                        return Uri.UnescapeDataString(rawSite);
                    }
                    return "";
                }

                foreach (string line in lines)
                {
                    if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                    {
                        string host = line.Substring(5).Trim();
                        int colonIdx = host.LastIndexOf(':');
                        string cleanHost = (colonIdx > 0) ? host.Substring(0, colonIdx) : host;
                        string portPart = (colonIdx > 0) ? host.Substring(colonIdx + 1) : "";
                        if (cleanHost != "127.0.0.1" && cleanHost != "localhost")
                        {
                            return cleanHost;
                        }
                        if (portPart != "9999" && portPart != "9998" && portPart != ActiveSinkholePort.ToString())
                        {
                            return host;
                        }
                    }
                }
            }
            catch {}

            return "";
        }

        private static void MaybeShowBrowserBlockNotification(string domain)
        {
            try
            {
                if (!IsForegroundWindowBrowser()) return;

                string cleanDomain = domain.Trim().ToLowerInvariant();
                if (cleanDomain.StartsWith("www."))
                {
                    cleanDomain = cleanDomain.Substring(4);
                }

                if (string.IsNullOrEmpty(cleanDomain)) return;

                // If blocking local code, explicitly notify when a local/LAN server is blocked by PAC sinkhole
                string hostOnly = cleanDomain;
                int cIdx = hostOnly.LastIndexOf(':');
                if (cIdx > 0 && !hostOnly.EndsWith("]"))
                {
                    hostOnly = hostOnly.Substring(0, cIdx);
                }
                if (IsBlockLocalCodeCurrentlyEnforced &&
                    (IsPrivateOrLoopbackHost(hostOnly) || hostOnly == "0.0.0.0" || hostOnly.EndsWith(".local")))
                {
                    if (!(cleanDomain == "127.0.0.1:9999" || cleanDomain == "127.0.0.1:9998" ||
                          cleanDomain == "localhost:9999" || cleanDomain == "localhost:9998"))
                    {
                        TriggerPopupNotification("שרת מקומי (" + cleanDomain + ")", "local");
                    }
                    return;
                }

                foreach (string ignored in SilentTelemetryDomains)
                {
                    if (cleanDomain == ignored || cleanDomain.EndsWith("." + ignored, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                TriggerPopupNotification(cleanDomain, "web");
            }
            catch {}
        }

        private static bool IsForegroundWindowBrowser()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return false;

                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return false;

                using (Process p = Process.GetProcessById((int)pid))
                {
                    return IsBrowserProcessName(p.ProcessName ?? "");
                }
            }
            catch
            {
                return false;
            }
        }

        private static void TriggerPopupNotification(string targetName, string mode)
        {
            string safeMode = (mode == "game" || mode == "local") ? mode : "web";
            bool isUrgent = (safeMode == "game" || safeMode == "local");
            lock (NotificationLock)
            {
                DateTime now = DateTime.UtcNow;
                double secondsSinceLast = (now - LastNotificationTime).TotalSeconds;

                double minCooldown = isUrgent ? 4.0 : 25.0;
                double sameTargetCooldown = isUrgent ? 8.0 : 60.0;

                if (secondsSinceLast < minCooldown) return;
                if (string.Equals(LastNotifiedTarget, targetName, StringComparison.OrdinalIgnoreCase) && secondsSinceLast < sameTargetCooldown) return;

                LastNotificationTime = now;
                LastNotifiedTarget = targetName;
            }

            try
            {
                string exePath = Assembly.GetExecutingAssembly().Location;
                string safeArg = targetName.Replace("\"", "");
                string safeRoom = (CurrentRoomDisplayLabel ?? "").Replace("\"", "");
                string csvWhitelist = string.Join(",", CurrentRoomWhitelist.ToArray()).Replace("\"", "");
                ProcessStartInfo psi = new ProcessStartInfo(exePath, "notify \"" + safeArg + "\" " + safeMode + " \"" + safeRoom + "\" \"" + csvWhitelist + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);
            }
            catch {}
        }

        private static string GetFriendlySiteLabel(string domain)
        {
            if (domain == "one-class.co.il") return "🎓 One-Class (one-class.co.il)";
            if (domain == "gemini.google.com") return "✨ Google Gemini AI";
            if (domain == "copilot.microsoft.com") return "🤖 Microsoft Copilot AI";
            if (domain == "classroom.google.com") return "📖 Google Classroom";
            if (domain == "docs.google.com") return "📝 Google Docs";
            if (domain == "drive.google.com") return "📁 Google Drive";
            if (domain == "edu.gov.il" || domain == "education.gov.il") return "🏫 משרד החינוך (" + domain + ")";
            return "🌐 " + domain;
        }

        private static string BuildHebrewBlockPageHtml(string blockedDomain, string roomLabel, List<string> allowedDomains)
        {
            string displayDomain = string.IsNullOrEmpty(blockedDomain) ? "אתר לא מורשה" : WebUtility.HtmlEncode(blockedDomain);
            string displayRoom = string.IsNullOrEmpty(roomLabel) ? "כעת מתקיים שיעור בכיתה" : WebUtility.HtmlEncode(roomLabel);

            StringBuilder linksHtml = new StringBuilder();
            if (allowedDomains != null && allowedDomains.Count > 0)
            {
                foreach (string dom in allowedDomains)
                {
                    string safeDom = WebUtility.HtmlEncode(dom);
                    string label = WebUtility.HtmlEncode(GetFriendlySiteLabel(dom));
                    linksHtml.Append("<a class='btn' href='https://" + safeDom + "'>" + label + "</a>");
                }
            }

            return "<!DOCTYPE html>" +
                   "<html dir='rtl' lang='he'>" +
                   "<head>" +
                   "<meta charset='utf-8'>" +
                   "<meta name='viewport' content='width=device-width, initial-scale=1.0'>" +
                   "<title>האתר נחסם - כעת מתקיים שיעור | SchoolFilter</title>" +
                   "<link rel='icon' type='image/svg+xml' href=\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'%3E%3Cpath d='M32 4L8 14v18c0 16.5 10.2 31.6 24 36 13.8-4.4 24-19.5 24-36V14L32 4z' fill='%23dc2626' stroke='%23fca5a5' stroke-width='2'/%3E%3Crect x='22' y='29' width='20' height='6' rx='3' fill='%23ffffff'/%3E%3C/svg%3E\">" +
                   "<style>" +
                   "*{box-sizing:border-box;font-family:'Segoe UI',system-ui,-apple-system,sans-serif}" +
                   "body{margin:0;min-height:100vh;background:linear-gradient(135deg,#0f172a 0%,#1e293b 100%);color:#0f172a;display:flex;align-items:center;justify-content:center;padding:20px;text-align:center}" +
                   ".card{background:#ffffff;max-width:620px;width:100%;border-radius:20px;padding:34px 30px;box-shadow:0 20px 50px rgba(0,0,0,0.35);border-top:8px solid #dc2626}" +
                   ".icon{width:68px;height:68px;background:#fef2f2;color:#dc2626;border-radius:50%;display:inline-flex;align-items:center;justify-content:center;font-size:34px;margin-bottom:14px;border:2px solid #fecaca}" +
                   "h1{color:#dc2626;margin:0 0 10px 0;font-size:25px;font-weight:800}" +
                   ".lesson-badge{display:inline-block;background:#fef3c7;color:#92400e;font-weight:700;padding:6px 16px;border-radius:999px;font-size:14px;margin-bottom:14px;border:1px solid #fde68a}" +
                   ".domain-box{background:#f8fafc;border:1px solid #e2e8f0;border-radius:10px;padding:9px 16px;margin:10px 0 16px 0;font-family:Consolas,monospace;font-size:15px;color:#334155;direction:ltr;font-weight:600}" +
                   "p{color:#475569;font-size:15px;line-height:1.6;margin:0 0 18px 0}" +
                   ".wl-box{background:#f0fdf4;border:1px solid #bbf7d0;border-radius:14px;padding:16px;text-align:center}" +
                   ".links-title{font-size:14px;font-weight:800;color:#166534;margin-bottom:12px}" +
                   ".links{display:flex;flex-wrap:wrap;gap:8px;justify-content:center}" +
                   ".btn{text-decoration:none;background:#ffffff;color:#1d4ed8;border:1px solid #bfdbfe;padding:8px 14px;border-radius:10px;font-weight:700;font-size:13px;transition:all 0.15s;box-shadow:0 1px 2px rgba(0,0,0,0.04)}" +
                   ".btn:hover{background:#2563eb;color:#ffffff}" +
                   "</style>" +
                   "</head>" +
                   "<body>" +
                   "<div class='card'>" +
                   "<div class='icon'>🛑</div>" +
                   "<h1>הגלישה לאתר זה נחסמה</h1>" +
                   "<div class='lesson-badge'>📚 מצב שיעור פעיל: " + displayRoom + "</div>" +
                   "<div class='domain-box'>" + displayDomain + "</div>" +
                   "<p>הכניסה לאתר זה חסומה כעת מאחר שהמחשב נמצא <strong>במצב שיעור</strong>.<br>להלן <strong>הרשימה הלבנה</strong> של האתרים המותרים כעת בחדר שלך:</p>" +
                   "<div class='wl-box'>" +
                   "<div class='links-title'>✅ הרשימה הלבנה שלך לשיעור (לחץ על אתר לכניסה):</div>" +
                   "<div class='links'>" + linksHtml.ToString() + "</div>" +
                   "</div>" +
                   "</div>" +
                   "</body>" +
                   "</html>";
        }

        private static bool AreAllUsersProxyEnforced()
        {
            bool checkedAny = false;
            try
            {
                if (IsRegistryRootProxyEnforced(Registry.CurrentUser, ""))
                {
                    checkedAny = true;
                }
                else if (!WindowsIdentity.GetCurrent().IsSystem)
                {
                    return false;
                }
            }
            catch { }

            try
            {
                string[] subKeyNames = Registry.Users.GetSubKeyNames();
                foreach (string sid in subKeyNames)
                {
                    if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                        !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            checkedAny = true;
                            if (!IsRegistryRootProxyEnforced(Registry.Users, sid + "\\"))
                            {
                                return false;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return checkedAny;
        }

        private static bool IsAnyUserProxyEnforced()
        {
            try
            {
                if (HasRegistryRootAnyProxy(Registry.CurrentUser, ""))
                {
                    return true;
                }
            }
            catch { }

            try
            {
                string[] subKeyNames = Registry.Users.GetSubKeyNames();
                foreach (string sid in subKeyNames)
                {
                    if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                        !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            if (HasRegistryRootAnyProxy(Registry.Users, sid + "\\"))
                            {
                                return true;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }

            return false;
        }

        private static bool IsRegistryRootProxyEnforced(RegistryKey root, string prefix)
        {
            using (RegistryKey regKey = root.OpenSubKey(prefix + @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
            {
                if (regKey == null) return false;
                string autoConfigUrl = regKey.GetValue("AutoConfigURL") as string;
                if (string.IsNullOrEmpty(autoConfigUrl) ||
                    autoConfigUrl.IndexOf("127.0.0.1:" + ActiveSinkholePort, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return false;
                }
            }

            using (RegistryKey connKey = root.OpenSubKey(prefix + @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Connections", false))
            {
                if (connKey == null) return false;
                byte[] data = connKey.GetValue("DefaultConnectionSettings") as byte[];
                if (data == null || data.Length < 12 || (data[8] & PROXY_TYPE_AUTO_PROXY_URL) == 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasRegistryRootAnyProxy(RegistryKey root, string prefix)
        {
            using (RegistryKey regKey = root.OpenSubKey(prefix + @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false))
            {
                if (regKey != null)
                {
                    string autoConfigUrl = regKey.GetValue("AutoConfigURL") as string;
                    if (!string.IsNullOrEmpty(autoConfigUrl)) return true;

                    object proxyEnable = regKey.GetValue("ProxyEnable");
                    if (proxyEnable is int && ((int)proxyEnable) != 0) return true;
                }
            }

            using (RegistryKey connKey = root.OpenSubKey(prefix + @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Connections", false))
            {
                if (connKey != null)
                {
                    byte[] data = connKey.GetValue("DefaultConnectionSettings") as byte[];
                    if (data != null && data.Length >= 12 && (data[8] & (PROXY_TYPE_PROXY | PROXY_TYPE_AUTO_PROXY_URL)) != 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static void SetWinInetPac(bool enable, string pacUrl)
        {
            try
            {
                INTERNET_PER_CONN_OPTION[] options = new INTERNET_PER_CONN_OPTION[2];
                options[0].dwOption = INTERNET_PER_CONN_FLAGS;
                options[0].Value.dwValue = enable
                    ? (PROXY_TYPE_AUTO_PROXY_URL | PROXY_TYPE_DIRECT)
                    : PROXY_TYPE_DIRECT;

                options[1].dwOption = INTERNET_PER_CONN_AUTOCONFIG_URL;
                options[1].Value.pszValue = Marshal.StringToHGlobalAuto(enable ? pacUrl : "");

                int optSize = Marshal.SizeOf(typeof(INTERNET_PER_CONN_OPTION));
                IntPtr optionsPtr = Marshal.AllocCoTaskMem(optSize * options.Length);

                for (int i = 0; i < options.Length; i++)
                {
                    IntPtr optPtr = new IntPtr(optionsPtr.ToInt64() + (i * optSize));
                    Marshal.StructureToPtr(options[i], optPtr, false);
                }

                INTERNET_PER_CONN_OPTION_LIST list = new INTERNET_PER_CONN_OPTION_LIST();
                list.dwSize = Marshal.SizeOf(typeof(INTERNET_PER_CONN_OPTION_LIST));
                list.pszConnection = IntPtr.Zero;
                list.dwOptionCount = options.Length;
                list.dwOptionError = 0;
                list.pOptions = optionsPtr;

                int listSize = Marshal.SizeOf(typeof(INTERNET_PER_CONN_OPTION_LIST));
                IntPtr listPtr = Marshal.AllocCoTaskMem(listSize);
                Marshal.StructureToPtr(list, listPtr, false);

                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_PER_CONNECTION_OPTION, listPtr, listSize);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
                InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);

                Marshal.FreeHGlobal(options[1].Value.pszValue);
                Marshal.FreeCoTaskMem(optionsPtr);
                Marshal.FreeCoTaskMem(listPtr);
            }
            catch {}
        }

        private static void ApplyPacToAllLoadedUsers(bool enable, string pacUrl)
        {
            try
            {
                try
                {
                    ApplyPacToRegistryRoot(Registry.CurrentUser, enable, pacUrl);
                }
                catch {}

                string[] subKeyNames = Registry.Users.GetSubKeyNames();
                foreach (string sid in subKeyNames)
                {
                    if (sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) &&
                        !sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using (RegistryKey userRoot = Registry.Users.OpenSubKey(sid, true))
                            {
                                if (userRoot != null)
                                {
                                    ApplyPacToRegistryRoot(userRoot, enable, pacUrl);
                                }
                            }
                        }
                        catch {}
                    }
                }
            }
            catch {}
        }

        private static void ApplyPacToRegistryRoot(RegistryKey rootKey, bool enable, string pacUrl)
        {
            try
            {
                using (RegistryKey inetKey = rootKey.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
                {
                    if (inetKey != null)
                    {
                        if (enable)
                        {
                            inetKey.SetValue("AutoConfigURL", pacUrl, RegistryValueKind.String);
                            inetKey.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                            inetKey.SetValue("AutoDetect", 0, RegistryValueKind.DWord);
                        }
                        else
                        {
                            inetKey.DeleteValue("AutoConfigURL", false);
                            inetKey.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                        }
                    }
                }

                using (RegistryKey connKey = rootKey.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Connections"))
                {
                    if (connKey != null)
                    {
                        UpdateConnectionBinaryValue(connKey, "DefaultConnectionSettings", enable, pacUrl);
                        UpdateConnectionBinaryValue(connKey, "SavedLegacySettings", enable, pacUrl);
                    }
                }
            }
            catch {}
        }

        private static void UpdateConnectionBinaryValue(RegistryKey connKey, string valueName, bool enable, string pacUrl)
        {
            try
            {
                int version = 1;
                byte[] existing = connKey.GetValue(valueName) as byte[];
                if (existing != null && existing.Length >= 8)
                {
                    version = BitConverter.ToInt32(existing, 4) + 1;
                }

                byte[] urlBytes = enable ? Encoding.ASCII.GetBytes(pacUrl) : new byte[0];
                int flags = enable ? (PROXY_TYPE_DIRECT | PROXY_TYPE_AUTO_PROXY_URL) : PROXY_TYPE_DIRECT;

                byte[] blob = new byte[24 + urlBytes.Length + 32];
                Buffer.BlockCopy(BitConverter.GetBytes(0x46), 0, blob, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(version), 0, blob, 4, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(flags), 0, blob, 8, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0), 0, blob, 12, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(0), 0, blob, 16, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(urlBytes.Length), 0, blob, 20, 4);
                if (urlBytes.Length > 0)
                {
                    Buffer.BlockCopy(urlBytes, 0, blob, 24, urlBytes.Length);
                }

                connKey.SetValue(valueName, blob, RegistryValueKind.Binary);
            }
            catch {}
        }
    }

    internal sealed class ClassroomBlockNotificationForm : Form
    {
        private System.Windows.Forms.Timer closeTimer;
        private int remainingSeconds = 5;

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        public ClassroomBlockNotificationForm(string targetName, string blockMode, string roomLabel, string csvWhitelist)
        {
            bool isGame = string.Equals(blockMode, "game", StringComparison.OrdinalIgnoreCase);
            bool isLocal = string.Equals(blockMode, "local", StringComparison.OrdinalIgnoreCase);

            this.Text = "SchoolFilter - חסימת גלישה בזמן שיעור";
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.Manual;
            this.Size = new Size(540, 320);
            this.TopMost = true;
            this.ShowInTaskbar = false;
            this.BackColor = Color.FromArgb(220, 38, 38);
            this.RightToLeft = RightToLeft.Yes;
            this.RightToLeftLayout = true;

            Rectangle workingArea = Screen.PrimaryScreen.WorkingArea;
            this.Location = new Point(
                workingArea.Left + (workingArea.Width - this.Width) / 2,
                workingArea.Top + 65
            );

            Panel contentPanel = new Panel
            {
                Location = new Point(3, 6),
                Size = new Size(this.Width - 6, this.Height - 9),
                BackColor = Color.White
            };

            Label badgeLabel = new Label
            {
                Text = "📚 מצב שיעור: " + (string.IsNullOrEmpty(roomLabel) ? "ישיבת נשמת התורה" : roomLabel),
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(146, 64, 14),
                BackColor = Color.FromArgb(254, 243, 199),
                AutoSize = false,
                Size = new Size(contentPanel.Width - 36, 26),
                Location = new Point(18, 12),
                TextAlign = ContentAlignment.MiddleCenter
            };

            Label titleLabel = new Label
            {
                Text = isLocal
                    ? "🛑 הרצת קוד מקומי נחסמה — כעת מתקיים שיעור!"
                    : (isGame
                        ? "🛑 המשחק נחסם ונסגר — כעת מתקיים שיעור!"
                        : "🛑 האתר נחסם לצפייה — כעת מתקיים שיעור!"),
                Font = new Font("Segoe UI", 13.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(220, 38, 38),
                AutoSize = false,
                Size = new Size(contentPanel.Width - 24, 30),
                Location = new Point(12, 42),
                TextAlign = ContentAlignment.MiddleCenter
            };

            Label targetLabel = new Label
            {
                Text = isLocal
                    ? "הקובץ / כתובת שנחסמה: " + targetName
                    : (isGame
                        ? "המשחק שנחסם: " + targetName
                        : "האתר שנחסם: " + targetName),
                Font = new Font("Segoe UI Semibold", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                AutoSize = false,
                Size = new Size(contentPanel.Width - 24, 22),
                Location = new Point(12, 74),
                TextAlign = ContentAlignment.MiddleCenter
            };

            Label wlTitleLabel = new Label
            {
                Text = "✅ הרשימה הלבנה שלך בחדר זה (לחץ על אתר לכניסה):",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(22, 101, 52),
                AutoSize = false,
                Size = new Size(contentPanel.Width - 24, 22),
                Location = new Point(12, 100),
                TextAlign = ContentAlignment.MiddleCenter
            };

            FlowLayoutPanel sitesFlow = new FlowLayoutPanel
            {
                Location = new Point(18, 125),
                Size = new Size(contentPanel.Width - 36, 125),
                BackColor = Color.FromArgb(240, 253, 244),
                BorderStyle = BorderStyle.FixedSingle,
                AutoScroll = true,
                Padding = new Padding(6)
            };

            string[] domains = (csvWhitelist ?? "").Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string rawDom in domains)
            {
                string dom = rawDom.Trim();
                if (string.IsNullOrEmpty(dom)) continue;
                Button siteBtn = new Button
                {
                    Text = dom,
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    AutoSize = true,
                    Height = 28,
                    BackColor = Color.White,
                    ForeColor = Color.FromArgb(29, 78, 216),
                    FlatStyle = FlatStyle.Flat,
                    Cursor = Cursors.Hand,
                    Margin = new Padding(3)
                };
                siteBtn.FlatAppearance.BorderColor = Color.FromArgb(191, 219, 254);
                string targetUrl = "https://" + dom;
                siteBtn.Click += (s, e) =>
                {
                    try { Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true }); } catch {}
                    this.Close();
                };
                sitesFlow.Controls.Add(siteBtn);
            }

            Button openPortalBtn = new Button
            {
                Text = "📋 פתח רשימה מלאה בדפדפן",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Size = new Size(260, 36),
                Location = new Point(30, 260),
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            openPortalBtn.FlatAppearance.BorderSize = 0;
            openPortalBtn.Click += (s, e) =>
            {
                try
                {
                    string url = "http://127.0.0.1:9999/?site=" + Uri.EscapeDataString(targetName);
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                }
                catch {}
                this.Close();
            };

            Button closeBtn = new Button
            {
                Text = "הבנתי, סגור (5)",
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
                Size = new Size(195, 36),
                Location = new Point(305, 260),
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(51, 65, 85),
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            closeBtn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            closeBtn.Click += (s, e) => this.Close();

            contentPanel.Controls.Add(badgeLabel);
            contentPanel.Controls.Add(titleLabel);
            contentPanel.Controls.Add(targetLabel);
            contentPanel.Controls.Add(wlTitleLabel);
            contentPanel.Controls.Add(sitesFlow);
            contentPanel.Controls.Add(openPortalBtn);
            contentPanel.Controls.Add(closeBtn);
            this.Controls.Add(contentPanel);

            closeTimer = new System.Windows.Forms.Timer();
            closeTimer.Interval = 1000;
            closeTimer.Tick += (s, e) =>
            {
                remainingSeconds--;
                if (remainingSeconds <= 0)
                {
                    closeTimer.Stop();
                    this.Close();
                }
                else
                {
                    closeBtn.Text = "הבנתי, סגור (" + remainingSeconds + ")";
                }
            };
            closeTimer.Start();
        }
    }
}
