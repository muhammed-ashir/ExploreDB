using System.Collections.Generic;

namespace ExploreDB.Services
{
    public class LearningTopic
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Icon { get; set; } = "bi-journal-text";
        public string ColorClass { get; set; } = "text-primary";
        public string Summary { get; set; } = string.Empty;
        public List<string> Keywords { get; set; } = new();

        public List<string> OverviewParagraphs { get; set; } = new();
        public List<string> KeyTakeaways { get; set; } = new();

        public List<SyntaxBlock> SyntaxBlocks { get; set; } = new();
        public List<SampleTable> SampleTables { get; set; } = new();
        public List<SqlExample> Examples { get; set; } = new();
        public List<PitfallComparison> Pitfalls { get; set; } = new();
        public List<string> PerformanceNotes { get; set; } = new();
        public string ExploreDbTip { get; set; } = string.Empty;

        public CheatSheetCard? CheatSheet { get; set; }
        public List<QuizQuestion> Quiz { get; set; } = new();
    }

    public class SyntaxBlock
    {
        public string Title { get; set; } = string.Empty;
        public string Syntax { get; set; } = string.Empty;
        public List<SyntaxClauseNote> Clauses { get; set; } = new();
    }

    public class SyntaxClauseNote
    {
        public string Clause { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
    }

    public class SampleTable
    {
        public string TableName { get; set; } = string.Empty;
        public string Caption { get; set; } = string.Empty;
        public List<string> Columns { get; set; } = new();
        public List<List<string>> Rows { get; set; } = new();
    }

    public class SqlExample
    {
        public string Title { get; set; } = string.Empty;
        public string Kind { get; set; } = "Conceptual";
        public string Description { get; set; } = string.Empty;
        public string Sql { get; set; } = string.Empty;
        public string TabName { get; set; } = "LearningDemo.sql";
        public SampleTable? ExpectedOutput { get; set; }
        public List<string> Walkthrough { get; set; } = new();
    }

    public class PitfallComparison
    {
        public string Title { get; set; } = string.Empty;
        public string Explanation { get; set; } = string.Empty;
        public string AvoidSql { get; set; } = string.Empty;
        public string PreferSql { get; set; } = string.Empty;
    }

    public class CheatSheetCard
    {
        public string Summary { get; set; } = string.Empty;
        public string QuickSyntax { get; set; } = string.Empty;
        public List<string> DoRules { get; set; } = new();
        public List<string> AvoidRules { get; set; } = new();
    }

    public class QuizQuestion
    {
        public string Question { get; set; } = string.Empty;
        public string? CodeSnippet { get; set; }
        public List<string> Options { get; set; } = new();
        public int CorrectIndex { get; set; }
        public string Explanation { get; set; } = string.Empty;
    }
}
