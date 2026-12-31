using System;
using System.CommandLine;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using WarHub.ArmouryModel.Source;
using WarHub.ArmouryModel.Source.BattleScribe;
using Xunit;

namespace WarHub.ArmouryModel.CliTool.Tests.Publish
{
    public sealed class UrlOptionTests : IDisposable
    {
        private const string IndexUrl = "https://example.com/data/index.bsi";
        private const string MirrorUrl = "https://mirror.example.org/data/index.bsi";

        private readonly DirectoryInfo tmp;

        public UrlOptionTests()
        {
            tmp = new DirectoryInfo(Path.Combine(Directory.GetCurrentDirectory(), "testing", Path.GetRandomFileName()));
            tmp.Create();
            using var gstFileStream = File.Create(Path.Combine(tmp.FullName, "test.gst"));
            NodeFactory.Gamesystem("Test").Serialize(gstFileStream);
        }

        public void Dispose() => tmp.Delete(recursive: true);

        [Fact]
        public void Url_options_parse_absolute_uris()
        {
            var result = Program.CreateCommand().Parse(
                $"publish --url {IndexUrl} --additional-urls {MirrorUrl}");

            result.Errors.Should().BeEmpty();
            result.GetValue<Uri>("--url").Should().Be(new Uri(IndexUrl));
            result.GetValue<Uri[]>("--additional-urls").Should().Equal(new Uri(MirrorUrl));
        }

        [Theory]
        [InlineData("--url")]
        [InlineData("--additional-urls")]
        public void Url_options_reject_relative_uri(string option)
        {
            var result = Program.CreateCommand().Parse($"publish {option} data/index.bsi");

            result.Errors.Should().ContainSingle()
                .Which.Message.Should().Be("Invalid URI 'data/index.bsi'.");
        }

        [Fact]
        public async Task Publish_index_with_urls_writes_them_into_the_index()
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await Program.CreateCommand()
                .Parse($"publish -a index -s \"{tmp}\" -o \"{tmp}\" -f index --url {IndexUrl} --additional-urls {MirrorUrl}")
                .InvokeAsync(new() { Output = output, Error = error });

            error.ToString().Should().BeEmpty();
            exitCode.Should().Be(0);
            var index = await File.ReadAllTextAsync(Path.Combine(tmp.FullName, "index.xml"));
            index.Should().Contain($"indexUrl=\"{IndexUrl}\"").And.Contain(MirrorUrl);
        }
    }
}
