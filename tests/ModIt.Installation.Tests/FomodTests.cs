using System.Text;
using ModIt.Installation.Fomod;

namespace ModIt.Installation.Tests;

/// <summary>The FOMOD reader and session: order, visibility by flags, group rules, priorities, replay, and unsafe input.</summary>
public sealed class FomodTests
{
    private const string Config = """
        <config>
          <moduleName>Demo</moduleName>
          <installSteps>
            <installStep name="Z Later">
              <visible><flagDependency flag="extras" value="On" /></visible>
              <optionalFileGroups>
                <group name="Extras" type="SelectAny"><plugins><plugin name="Extra"><description /><files><file source="extra.esp" /></files><typeDescriptor><type name="Optional" /></typeDescriptor></plugin></plugins></group>
              </optionalFileGroups>
            </installStep>
            <installStep name="A First">
              <optionalFileGroups order="Explicit">
                <group name="Main" type="SelectExactlyOne">
                  <plugins order="Explicit">
                    <plugin name="Low"><description>low</description><files><folder source="low" destination="" priority="0" /></files><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                    <plugin name="High"><description>high</description><files><folder source="high" destination="" priority="5" /></files><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                  </plugins>
                </group>
                <group name="More" type="SelectAny">
                  <plugins>
                    <plugin name="Turn on extras"><description /><conditionFlags><flag name="extras">On</flag></conditionFlags><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                    <plugin name="Always"><description /><files><file source="always.txt" destination="docs/always.txt" alwaysInstall="true" /></files><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                    <plugin name="Broken"><description /><files><file source="..\..\evil.dll" destination="evil.dll" /></files><typeDescriptor><type name="NotUsable" /></typeDescriptor></plugin>
                  </plugins>
                </group>
              </optionalFileGroups>
            </installStep>
          </installSteps>
        </config>
        """;

    private static readonly string[] Archive = ["low/a.txt", "low/b.txt", "high/a.txt", "extra.esp", "always.txt", "fomod/ModuleConfig.xml"];

    private static FomodSession Session() => new(FomodReader.Read(Encoding.UTF8.GetBytes(Config)));

    [Fact]
    public void Steps_AreInNameOrderByDefault_AndShowByTheFlagsEarlierChoicesSet()
    {
        var session = Session();
        Assert.Equal(["A First", "Z Later"], session.Config.Steps.Select(s => s.Name)); // Ascending is the default order
        Assert.Equal(["Always", "Broken", "Turn on extras"], session.Config.Steps[0].Groups[1].Options.Select(o => o.Name));
        Assert.Equal([0], session.VisibleSteps());

        session.UseDefaults(0);
        session.Choose(0, 1, 2, true); // Turn on extras
        Assert.Equal([0, 1], session.VisibleSteps());
    }

    [Fact]
    public void GroupRules_AreKept()
    {
        var session = Session();
        session.UseDefaults(0);
        Assert.Equal([0], session.Chosen(0, 0)); // pick-one with nothing recommended: the first
        session.Choose(0, 0, 1, true);
        Assert.Equal([1], session.Chosen(0, 0)); // choosing one clears the other
        session.Choose(0, 0, 1, false);
        Assert.Equal([1], session.Chosen(0, 0)); // a pick-one group can't be left empty
        Assert.False(session.CanChange(0, 1, 1)); // not usable
        session.Choose(0, 1, 1, true);
        Assert.Empty(session.Chosen(0, 1));
        Assert.Null(session.Problem(0));
    }

    [Fact]
    public void Files_GoByPriority_AlwaysInstallFilesCome_AndPathsLeavingTheArchiveAreRefused()
    {
        var session = Session();
        session.UseDefaults(0);
        session.Choose(0, 0, 1, true); // High (priority 5) overrides nothing yet: only it is chosen
        var result = session.Resolve(Archive);
        Assert.Equal(["a.txt", "docs/always.txt"], result.Files.Select(f => f.Target));
        Assert.Equal("high/a.txt", result.Files[0].Source);

        // A later, lower-priority option loses to a higher one on the same path.
        var both = new FomodSession(FomodReader.Read(Encoding.UTF8.GetBytes(Config.Replace("SelectExactlyOne", "SelectAny", StringComparison.Ordinal))));
        both.UseDefaults(0);
        both.Choose(0, 0, 0, true);
        both.Choose(0, 0, 1, true);
        var resolved = both.Resolve(Archive);
        Assert.Equal("high/a.txt", resolved.Files.Single(f => f.Target == "a.txt").Source);
        Assert.Contains(resolved.Files, f => f.Target == "b.txt");

        Assert.Null(FomodSession.Clean("..\\..\\evil.dll"));
        Assert.Null(FomodSession.Clean("C:/Windows/x.dll"));
        Assert.Equal("a/b.txt", FomodSession.Clean(".\\a\\\\b.txt/"));
    }

    [Fact]
    public void RecordedChoices_ReplayByName()
    {
        var first = Session();
        first.UseDefaults(0);
        first.Choose(0, 0, 1, true);
        first.Choose(0, 1, 2, true);
        first.UseDefaults(1);
        first.Choose(1, 0, 0, true);
        var choices = first.Choices();

        var again = Session();
        Assert.Empty(again.Apply(choices));
        Assert.Equal(first.Resolve(Archive).Files, again.Resolve(Archive).Files);
        Assert.Contains(again.Resolve(Archive).Files, f => f.Target == "extra.esp");
    }

    [Fact]
    public void Dtds_AreRefused_AndBadEncodingDeclarationsAreRead()
    {
        var withDtd = """<?xml version="1.0"?><!DOCTYPE config [<!ENTITY x SYSTEM "file:///c:/windows/win.ini">]><config><moduleName>&x;</moduleName></config>""";
        Assert.Throws<InvalidDataException>(() => FomodReader.Read(Encoding.UTF8.GetBytes(withDtd)));

        // Says UTF-16, is UTF-8 (common in the wild).
        var mislabelled = """<?xml version="1.0" encoding="UTF-16"?><config><moduleName>Mislabelled</moduleName></config>""";
        Assert.Equal("Mislabelled", FomodReader.Read(Encoding.UTF8.GetBytes(mislabelled)).ModuleName);

        // UTF-16 with its byte order mark.
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("""<?xml version="1.0" encoding="UTF-16"?><config><moduleName>Wide</moduleName></config>""")).ToArray();
        Assert.Equal("Wide", FomodReader.Read(utf16).ModuleName);
    }
}
