using Avalonia;
using Avalonia.Controls;
using AvaloniaEdit;

namespace ParserDesigner.CrossPlatform;

internal sealed record ParserTemplate(string Name, string Family, string Description, string Source, string SampleMessage)
{
    public override string ToString() => $"{Name} ({Family})";
}

/// <summary>Lets the user start a fresh parser from a clean template for any of the six supported connector parser families.</summary>
internal sealed class NewParserDialog : Window
{
    internal static readonly ParserTemplate[] Templates =
    [
        new(
            "Regex / Syslog",
            "Regex",
            "Standard *.sdkrfilereader.properties regex parser with tokens, event mapping and severity rules.",
            MainWindow.Example,
            "status=404 message=Resource missing"),
        new(
            "JSON",
            "JSON",
            "Standalone *.jsonparser.properties with trigger.node.location, nested JSON paths and additionaldata.enabled.",
            "# connector parser JSON Configuration File\ntrigger.node.location=/\nadditionaldata.enabled=true\ntoken.count=4\ntoken[0].name=Timestamp\ntoken[0].location=/timestamp\ntoken[0].type=TimeStamp\ntoken[0].format=yyyy-MM-dd'T'HH:mm:ssXXX\ntoken[1].name=User\ntoken[1].location=/actor/user\ntoken[1].type=String\ntoken[2].name=SourceIp\ntoken[2].location=/network/srcIp\ntoken[2].type=IPAddress\ntoken[3].name=Action\ntoken[3].location=/action\ntoken[3].type=String\nevent.name=__stringConstant(\"JSON Event\")\nevent.deviceReceiptTime=Timestamp\nevent.sourceUserName=User\nevent.sourceAddress=SourceIp\nevent.deviceAction=Action\n",
            "{\"timestamp\":\"2026-10-20T12:00:00Z\",\"actor\":{\"user\":\"alice\"},\"network\":{\"srcIp\":\"192.0.2.10\"},\"action\":\"login\",\"tenant\":\"prod\"}"),
        new(
            "Delimited (CSV / TSV / pipe)",
            "Delimited",
            "Column-oriented *.sdkfilereader.properties parser with delimiter, quoting, trimming and comment skipping.",
            "# connector parser Delimited Configuration File\ndelimiter=,\nquote=\"\ntrim.tokens=true\ncomments.start.with=#\ntoken.count=5\ntoken[0].name=Timestamp\ntoken[0].type=TimeStamp\ntoken[0].format=yyyy-MM-dd HH:mm:ss\ntoken[1].name=Action\ntoken[1].type=String\ntoken[2].name=SourceIp\ntoken[2].type=IPAddress\ntoken[3].name=DestPort\ntoken[3].type=Integer\ntoken[4].name=Message\ntoken[4].type=String\nevent.name=__stringConstant(\"Delimited Event\")\nevent.deviceReceiptTime=Timestamp\nevent.deviceAction=Action\nevent.sourceAddress=SourceIp\nevent.destinationPort=DestPort\nevent.message=Message\n",
            "2026-10-20 12:00:00,ALLOW,192.0.2.10,443,\"HTTPS connection allowed\""),
        new(
            "Key-value",
            "Key-value",
            "Pair-based *.sdkkeyvaluefilereader.properties parser supporting custom key.delimiter (space, comma, &&) and additionaldata.",
            "# connector parser Key-Value Configuration File\nkey.delimiter=\\ \nkey.value.delimiter==\ntrim.tokens=true\nadditionaldata.enabled=true\ntoken.count=4\ntoken[0].name=User\ntoken[0].location=user\ntoken[0].type=String\ntoken[1].name=SourceIp\ntoken[1].location=src\ntoken[1].type=IPAddress\ntoken[2].name=DestPort\ntoken[2].location=dport\ntoken[2].type=Integer\ntoken[3].name=Action\ntoken[3].location=action\ntoken[3].type=String\nevent.name=__stringConstant(\"Key-Value Event\")\nevent.sourceUserName=User\nevent.sourceAddress=SourceIp\nevent.destinationPort=DestPort\nevent.deviceAction=Action\n",
            "user=alice src=192.0.2.10 dport=443 action=allow host=gw01"),
        new(
            "XML",
            "XML",
            "XPath-based *.xmlparser.properties parser with trigger.node.location, element and @attribute selectors, and XXE protection.",
            "# connector parser XML Configuration File\ntrigger.node.location=/Events/Event\nadditionaldata.enabled=true\ntoken.count=4\ntoken[0].name=EventId\ntoken[0].location=System/EventID\ntoken[0].type=String\ntoken[1].name=EventTime\ntoken[1].location=System/TimeCreated/@SystemTime\ntoken[1].type=TimeStamp\ntoken[1].format=yyyy-MM-dd'T'HH:mm:ssXXX\ntoken[2].name=User\ntoken[2].location=EventData/TargetUserName\ntoken[2].type=String\ntoken[3].name=SourceIp\ntoken[3].location=EventData/IpAddress\ntoken[3].type=IPAddress\nevent.name=__stringConstant(\"XML Event\")\nevent.deviceEventClassId=EventId\nevent.deviceReceiptTime=EventTime\nevent.sourceUserName=User\nevent.sourceAddress=SourceIp\n",
            "<Events>\n  <Event>\n    <System>\n      <EventID>4624</EventID>\n      <TimeCreated SystemTime=\"2026-10-20T12:00:00Z\" />\n    </System>\n    <EventData>\n      <TargetUserName>alice</TargetUserName>\n      <IpAddress>192.0.2.15</IpAddress>\n    </EventData>\n  </Event>\n</Events>"),
        new(
            "Database (offline SQL)",
            "Database",
            "SQL *.sdkdatabase.properties parser tested offline against JSON, CSV (with header), or key=value sample rows.",
            "# connector parser Database Configuration File\nquery=SELECT event_id, event_time, username, src_ip, action FROM security_audit\nadditionaldata.enabled=true\ntoken.count=5\ntoken[0].name=EventId\ntoken[0].location=event_id\ntoken[0].type=String\ntoken[1].name=EventTime\ntoken[1].location=event_time\ntoken[1].type=TimeStamp\ntoken[1].format=yyyy-MM-dd HH:mm:ss\ntoken[2].name=User\ntoken[2].location=username\ntoken[2].type=String\ntoken[3].name=SourceIp\ntoken[3].location=src_ip\ntoken[3].type=IPAddress\ntoken[4].name=Action\ntoken[4].location=action\ntoken[4].type=String\nevent.name=__stringConstant(\"Database Audit Event\")\nevent.deviceEventClassId=EventId\nevent.deviceReceiptTime=EventTime\nevent.sourceUserName=User\nevent.sourceAddress=SourceIp\nevent.deviceAction=Action\n",
            "{\"event_id\":\"1001\",\"event_time\":\"2026-10-20 12:00:00\",\"username\":\"alice\",\"src_ip\":\"192.0.2.21\",\"action\":\"GRANT\"}")
    ];

    private readonly ListBox list = new() { ItemsSource = Templates, SelectedIndex = 0 };
    private readonly TextBlock description = Ui.Label("");
    private readonly TextEditor previewSource = Ui.PropertiesEditor(readOnly: true);
    private readonly TextEditor previewSample = Ui.Editor(readOnly: true);

    public NewParserDialog()
    {
        Ui.Setup(this, "New parser template", 980, 660);
        MinWidth = 760;
        MinHeight = 520;

        void UpdatePreview()
        {
            if (list.SelectedItem is not ParserTemplate tpl)
                return;
            description.Text = tpl.Description;
            previewSource.Text = tpl.Source;
            previewSample.Text = tpl.SampleMessage;
        }
        list.SelectionChanged += (_, _) => UpdatePreview();
        UpdatePreview();

        var use = Ui.Button("Use template", () =>
        {
            if (list.SelectedItem is ParserTemplate tpl)
                Close(tpl);
        }, "Load this starter configuration and sample message into the workbench.");

        Content = new Border
        {
            Padding = new Thickness(18),
            Child = Ui.Rows("Auto,*,Auto",
                Ui.Label("Choose a connector parser parser family to create a working starter configuration and sample message."),
                Ui.Columns("240,*",
                    list,
                    Ui.Rows("Auto,Auto,2*,Auto,*",
                        description,
                        Ui.Label("Starter .properties"),
                        previewSource,
                        Ui.Label("Starter sample message"),
                        previewSample)),
                Ui.Bar(use, Ui.Button("Cancel", () => Close()), Ui.Help(this, "parser-formats")))
        };
        Ui.HelpKey(this, "parser-formats");
    }
}
