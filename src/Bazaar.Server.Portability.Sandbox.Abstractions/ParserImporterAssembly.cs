namespace Bazaar.Server.Portability.Sandbox;

/// <summary>
/// An importer assembly the parser child loads (doc 44 section 8.3). Each importer module's component registers one, with the
/// location of its assembly. The sandbox takes the distinct paths from all registrations, so no list lives in the Host.
/// </summary>
public sealed record ParserImporterAssembly(string Path);
