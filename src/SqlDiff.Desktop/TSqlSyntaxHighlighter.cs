using System.IO;
using System.Xml;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;

namespace SqlDiff.Desktop;

internal static class TSqlSyntaxHighlighter
{
    private static IHighlightingDefinition? _darkHighlighting;
    private static IHighlightingDefinition? _lightHighlighting;

    public static IHighlightingDefinition GetHighlighting(AppTheme theme)
    {
        if (theme == AppTheme.Light)
            return _lightHighlighting ??= LoadDefinition(isDark: false);

        return _darkHighlighting ??= LoadDefinition(isDark: true);
    }

    private static IHighlightingDefinition LoadDefinition(bool isDark)
    {
        string commentColor = isDark ? "#6A9955" : "#008000";
        string stringColor = isDark ? "#CE9178" : "#A31515";
        string keywordColor = isDark ? "#569CD6" : "#0000FF";
        string typeColor = isDark ? "#4EC9B0" : "#267F99";
        string functionColor = isDark ? "#DCDCAA" : "#795E26";
        string identifierColor = isDark ? "#9CDCFE" : "#001080";
        string numberColor = isDark ? "#B5CEA8" : "#098658";
        string variableColor = isDark ? "#C586C0" : "#AF00DB";
        string batchColor = isDark ? "#C586C0" : "#800080";

        string xshd = $@"<?xml version=""1.0""?>
<SyntaxDefinition name=""TSQL"" xmlns=""http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008"">
  <Color name=""Comment"" foreground=""{commentColor}"" fontStyle=""italic"" />
  <Color name=""String"" foreground=""{stringColor}"" />
  <Color name=""Keyword"" foreground=""{keywordColor}"" fontWeight=""bold"" />
  <Color name=""DataType"" foreground=""{typeColor}"" />
  <Color name=""Function"" foreground=""{functionColor}"" />
  <Color name=""BracketIdentifier"" foreground=""{identifierColor}"" />
  <Color name=""Number"" foreground=""{numberColor}"" />
  <Color name=""Variable"" foreground=""{variableColor}"" />
  <Color name=""Batch"" foreground=""{batchColor}"" fontWeight=""bold"" />

  <RuleSet ignoreCase=""true"">
    <Span color=""Comment"" begin=""--"" />
    <Span color=""Comment"" multiline=""true"" begin=""/\*"" end=""\*/"" />

    <Span color=""String"" multiline=""true"" begin=""N'"" end=""'"">
      <RuleSet><Span begin=""''"" end="""" /></RuleSet>
    </Span>
    <Span color=""String"" multiline=""true"" begin=""'"" end=""'"">
      <RuleSet><Span begin=""''"" end="""" /></RuleSet>
    </Span>

    <Span color=""BracketIdentifier"" begin=""\["" end=""\]"" />

    <Rule color=""Variable"">@@?[A-Za-z_][A-Za-z0-9_]*</Rule>
    <Rule color=""Number"">\b0x[0-9A-Fa-f]+\b|\b\d+(\.\d+)?\b</Rule>

    <Keywords color=""Batch"">
      <Word>GO</Word>
    </Keywords>

    <Keywords color=""Keyword"">
      <Word>ADD</Word><Word>ALL</Word><Word>ALTER</Word><Word>AND</Word><Word>AS</Word><Word>ASC</Word>
      <Word>AUTHORIZATION</Word><Word>BEGIN</Word><Word>BETWEEN</Word><Word>BY</Word><Word>CASCADE</Word>
      <Word>CASE</Word><Word>CHECK</Word><Word>CLUSTERED</Word><Word>COLLATE</Word><Word>COLUMN</Word>
      <Word>COMMIT</Word><Word>CONSTRAINT</Word><Word>CREATE</Word><Word>CROSS</Word><Word>DECLARE</Word>
      <Word>DEFAULT</Word><Word>DELETE</Word><Word>DESC</Word><Word>DISTINCT</Word><Word>DROP</Word>
      <Word>ELSE</Word><Word>END</Word><Word>EXEC</Word><Word>EXECUTE</Word><Word>EXISTS</Word>
      <Word>FOR</Word><Word>FOREIGN</Word><Word>FROM</Word><Word>FULL</Word><Word>FUNCTION</Word>
      <Word>GROUP</Word><Word>HAVING</Word><Word>IDENTITY</Word><Word>IDENTITY_INSERT</Word><Word>IF</Word>
      <Word>IN</Word><Word>INCLUDE</Word><Word>INDEX</Word><Word>INNER</Word><Word>INSERT</Word>
      <Word>INTO</Word><Word>IS</Word><Word>JOIN</Word><Word>KEY</Word><Word>LEFT</Word><Word>LIKE</Word>
      <Word>MERGE</Word><Word>NO</Word><Word>NOCHECK</Word><Word>NOCOUNT</Word><Word>NONCLUSTERED</Word>
      <Word>NOT</Word><Word>NULL</Word><Word>OFF</Word><Word>ON</Word><Word>OR</Word><Word>ORDER</Word>
      <Word>OUTER</Word><Word>OVER</Word><Word>PERSISTED</Word><Word>PRIMARY</Word><Word>PROC</Word>
      <Word>PROCEDURE</Word><Word>REFERENCES</Word><Word>REPLICATION</Word><Word>RETURN</Word>
      <Word>RETURNS</Word><Word>RIGHT</Word><Word>ROLLBACK</Word><Word>ROWGUIDCOL</Word><Word>SCHEMA</Word>
      <Word>SELECT</Word><Word>SEQUENCE</Word><Word>SET</Word><Word>SPARSE</Word><Word>TABLE</Word>
      <Word>THEN</Word><Word>TOP</Word><Word>TRAN</Word><Word>TRANSACTION</Word><Word>TRIGGER</Word>
      <Word>TRY</Word><Word>CATCH</Word><Word>TYPE</Word><Word>UNION</Word><Word>UNIQUE</Word>
      <Word>UPDATE</Word><Word>USE</Word><Word>VALUES</Word><Word>VIEW</Word><Word>WHEN</Word>
      <Word>WHERE</Word><Word>WHILE</Word><Word>WITH</Word><Word>XACT_ABORT</Word>
    </Keywords>

    <Keywords color=""DataType"">
      <Word>BIGINT</Word><Word>BINARY</Word><Word>BIT</Word><Word>CHAR</Word><Word>DATE</Word>
      <Word>DATETIME</Word><Word>DATETIME2</Word><Word>DATETIMEOFFSET</Word><Word>DEC</Word><Word>DECIMAL</Word>
      <Word>FLOAT</Word><Word>GEOGRAPHY</Word><Word>GEOMETRY</Word><Word>HIERARCHYID</Word><Word>IMAGE</Word>
      <Word>INT</Word><Word>INTEGER</Word><Word>MAX</Word><Word>MONEY</Word><Word>NCHAR</Word>
      <Word>NTEXT</Word><Word>NUMERIC</Word><Word>NVARCHAR</Word><Word>REAL</Word><Word>ROWVERSION</Word>
      <Word>SMALLDATETIME</Word><Word>SMALLINT</Word><Word>SMALLMONEY</Word><Word>SQL_VARIANT</Word>
      <Word>SYSNAME</Word><Word>TEXT</Word><Word>TIME</Word><Word>TIMESTAMP</Word><Word>TINYINT</Word>
      <Word>UNIQUEIDENTIFIER</Word><Word>VARBINARY</Word><Word>VARCHAR</Word><Word>XML</Word>
    </Keywords>

    <Keywords color=""Function"">
      <Word>CAST</Word><Word>COALESCE</Word><Word>CONVERT</Word><Word>COUNT</Word><Word>GETDATE</Word>
      <Word>GETUTCDATE</Word><Word>ISNULL</Word><Word>LEN</Word><Word>LOWER</Word><Word>LTRIM</Word>
      <Word>NEWID</Word><Word>NEWSEQUENTIALID</Word><Word>OBJECT_ID</Word><Word>REPLACE</Word>
      <Word>RTRIM</Word><Word>SP_EXECUTESQL</Word><Word>SUM</Word><Word>SYSUTCDATETIME</Word><Word>UPPER</Word>
    </Keywords>
  </RuleSet>
</SyntaxDefinition>";

        using var stringReader = new StringReader(xshd);
        using var xmlReader = XmlReader.Create(stringReader);
        return HighlightingLoader.Load(xmlReader, HighlightingManager.Instance);
    }
}
