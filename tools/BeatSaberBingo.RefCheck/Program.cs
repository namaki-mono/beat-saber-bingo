using Mono.Cecil;
// Checks a built mod DLL against a game install: every game, BSML, SiraUtil and SongCore type and member it uses must
// exist there. Catches what a source build misses, such as a field that became a property (DESIGN 5.3).
// Usage: dotnet run --project tools/BeatSaberBingo.RefCheck -- <BeatSaberBingo.dll> <game folder>
if (args.Length != 2) { Console.WriteLine("Usage: <mod dll> <game folder>"); return 2; }
var game = args[1];
var resolver = new DefaultAssemblyResolver();
foreach (var d in new[] { "Beat Saber_Data/Managed", "Libs", "Plugins" }) resolver.AddSearchDirectory(Path.Combine(game, d));
var mod = ModuleDefinition.ReadModule(args[0], new ReaderParameters { AssemblyResolver = resolver });
int bad = 0;
string[] skip = { "mscorlib", "System", "netstandard", "BeatSaberPlaylistsLib" };
bool Skipped(TypeReference t) { var s = t.Scope?.Name ?? ""; return skip.Any(k => s == k || s.StartsWith(k + ".")); }
foreach (var t in mod.GetTypeReferences())
{
    if (Skipped(t)) continue;
    try { if (t.Resolve() == null) { Console.WriteLine($"TYPE  {t.FullName} [{t.Scope}]"); bad++; } }
    catch (Exception e) { Console.WriteLine($"TYPE  {t.FullName} [{t.Scope}]: {e.Message}"); bad++; }
}
foreach (var m in mod.GetMemberReferences())
{
    var dt = m.DeclaringType; if (dt == null || Skipped(dt.GetElementType())) continue;
    try { var r = m is MethodReference mr ? (IMemberDefinition)mr.Resolve() : ((FieldReference)m).Resolve(); if (r == null) { Console.WriteLine($"MEMBER {m.FullName}"); bad++; } }
    catch (Exception e) { Console.WriteLine($"MEMBER {m.FullName}: {e.Message}"); bad++; }
}
Console.WriteLine($"{bad} unresolved");
return bad == 0 ? 0 : 1;
