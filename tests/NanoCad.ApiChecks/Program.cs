// Scanner adapted from veb86/TeplovPrint-AutoCAD, tests/NcadBatchPlot.Tests (see LICENSE).
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using NanoCad.ApiChecks;

var used = NanoCadApiStubs.FindHostApiReferences(args.Single());
if (used.Count == 0)
    throw new InvalidDataException("Expected nanoCAD API references.");

foreach (var version in new[] { "24", "25", "26" })
{
    var api = Path.Combine(AppContext.BaseDirectory, version);
    var defined = NanoCadApiStubs.FindDefinedMembers(api);
    var stubs = NanoCadApiStubs.FindStubs(api);
    Console.WriteLine($"nanoCAD {version}: checking {used.Count} references, {stubs.Count} stubs");
    foreach (var member in used.Where(m => !defined.Contains(m) || stubs.Contains(m)))
    {
        Console.Error.WriteLine($"nanoCAD {version}: missing or unimplemented {member}");
        Environment.ExitCode = 1;
    }
}

// NETLOAD discovers public commands by attribute. Inspect metadata without loading native CAD DLLs.
using var plugin = File.OpenRead(args.Single());
using var pe = new PEReader(plugin);
var metadata = pe.GetMetadataReader();
var commands = new List<string>();
foreach (var handle in metadata.CustomAttributes)
{
    var attribute = metadata.GetCustomAttribute(handle);
    if (attribute.Parent.Kind != HandleKind.MethodDefinition ||
        attribute.Constructor.Kind != HandleKind.MemberReference)
        continue;
    var type = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
    if (type.Kind != HandleKind.TypeReference)
        continue;
    var reference = metadata.GetTypeReference((TypeReferenceHandle)type);
    if (metadata.GetString(reference.Namespace) != "Teigha.Runtime" ||
        metadata.GetString(reference.Name) != "CommandMethodAttribute")
        continue;
    var method = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Parent);
    if ((method.Attributes & System.Reflection.MethodAttributes.MemberAccessMask) != System.Reflection.MethodAttributes.Public)
        throw new InvalidDataException("CAD command must be public.");
    var blob = metadata.GetBlobReader(attribute.Value);
    if (blob.ReadUInt16() != 1 || blob.ReadSerializedString() is not string name)
        throw new InvalidDataException("Invalid command attribute.");
    commands.Add(name);
}
if (!commands.Order().SequenceEqual(new[] { "DB_EDIT", "DB_EXPORT_SELECTION" }))
    throw new InvalidDataException("Unexpected nanoCAD commands: " + string.Join(", ", commands));
