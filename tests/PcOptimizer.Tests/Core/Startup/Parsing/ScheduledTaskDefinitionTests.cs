using PcOptimizer.Core.Startup.Parsing;

namespace PcOptimizer.Tests.Core.Startup.Parsing;

public class ScheduledTaskDefinitionTests
{
    private const string Exec = @"<Exec><Command>""C:\Mon App\été.exe""</Command><Arguments>/x &amp; /y</Arguments></Exec>";

    private static string Task(string triggers, string actions = Exec) =>
        $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Author>PC\Zoé</Author></RegistrationInfo>
          <Triggers>{triggers}</Triggers>
          <Settings><Enabled>true</Enabled></Settings>
          <Actions Context="Author">{actions}</Actions>
        </Task>
        """;

    [Fact]
    public void Ouverture_de_session_et_programme_lus()
    {
        Assert.Equal(
            new ScheduledTaskDefinition { RunsAtLogon = true, Program = @"""C:\Mon App\été.exe""", Arguments = "/x & /y" },
            ScheduledTaskDefinition.Parse(Task("<LogonTrigger><UserId>PC\\Zoé</UserId></LogonTrigger>")));
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("<LogonTrigger />", true, false)]
    [InlineData("<LogonTrigger><Enabled>true</Enabled></LogonTrigger>", true, false)]
    [InlineData("<LogonTrigger><Enabled>false</Enabled></LogonTrigger>", false, false)]
    [InlineData("<LogonTrigger><Enabled> 0 </Enabled></LogonTrigger>", false, false)]
    [InlineData("<BootTrigger />", false, false)]
    [InlineData("<LogonTrigger /><BootTrigger />", true, false)]
    [InlineData("<LogonTrigger /><CalendarTrigger />", true, true)]
    [InlineData("<LogonTrigger /><CalendarTrigger><Enabled>false</Enabled></CalendarTrigger>", true, false)]
    [InlineData("<LogonTrigger /><TimeTrigger><Repetition><Interval>PT1H</Interval></Repetition></TimeTrigger>", true, true)]
    [InlineData("<LogonTrigger /><TimeTrigger><StartBoundary>2020-01-01T00:00:00</StartBoundary></TimeTrigger>", true, false)]
    public void Declencheurs(string triggers, bool logon, bool schedule)
    {
        var definition = ScheduledTaskDefinition.Parse(Task(triggers))!;
        Assert.Equal(logon, definition.RunsAtLogon);
        Assert.Equal(schedule, definition.RunsOnSchedule);
    }

    [Fact]
    public void Composant_interne_sans_programme()
    {
        var definition = ScheduledTaskDefinition.Parse(Task("<LogonTrigger />", "<ComHandler><ClassId>{0}</ClassId></ComHandler>"))!;
        Assert.True(definition.RunsAtLogon);
        Assert.Null(definition.Program);
        Assert.Null(definition.Arguments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pas du XML")]
    [InlineData("<Autre />")]
    [InlineData("<Task><Triggers>")]
    [InlineData("<!DOCTYPE Task [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><Task>&x;</Task>")]
    public void Definition_illisible_ou_piegee_refusee(string? xml)
    {
        Assert.Null(ScheduledTaskDefinition.Parse(xml));
    }
}
