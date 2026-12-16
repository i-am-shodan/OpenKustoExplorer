namespace OpenKustoExplorer.Kusto.Gateway.V1;

#pragma warning disable CS1591, MA0048, SA1402, SA1600, SA1601, SA1602

public static partial class KustoGatewayContracts
{
    /// <summary>Identifies one direct recorded-session store operation.</summary>
    public enum KustoGatewayRecordingOperationKind
    {
        GetSessions,
        GetSession,
        GetInterests,
        CreateSession,
        AppendSession,
        StopRecording,
        PauseRecording,
        BeginExecution,
        CompleteExecution,
        RenameExecution,
        DeleteExecution,
        AddMark,
        AddMarks,
        RemoveMark,
        SetEndpoint,
        ClearEndpoint,
        DeleteSession,
        ImportSessionCopy,
    }

    /// <summary>Carries one owner-scoped recorded-session operation.</summary>
    public sealed class KustoGatewayRecordingRequest
    {
        public KustoGatewayRecordedValueCoordinate? Coordinate { get; init; }

        public KustoGatewayRecordedValueCoordinate[] Coordinates { get; init; } = [];

        public Guid[] DiscardedExecutionIds { get; init; } = [];

        public KustoGatewayRecordedExecutionCompletion? ExecutionCompletion { get; init; }

        public Guid ExecutionId { get; init; }

        public KustoGatewayRecordedExecutionStart? ExecutionStart { get; init; }

        public int KindValue { get; init; }

        public Guid MarkId { get; init; }

        public string? Name { get; init; }

        public Guid OperationId { get; init; }

        public KustoGatewayRecordingOperationKind OperationKind { get; init; }

        public Guid PeriodId { get; init; }

        public Guid SessionId { get; init; }

        public string? SessionJson { get; init; }

        public DateTimeOffset TimestampUtc { get; init; }

        public int Version { get; init; }
    }

    /// <summary>Returns the result of one direct recorded-session operation.</summary>
    public sealed class KustoGatewayRecordingResponse
    {
        public KustoGatewayRecordedInterest[] Interests { get; init; } = [];

        public KustoGatewayRecordedMark[] Marks { get; init; } = [];

        public KustoGatewayRecordingPeriod? Period { get; init; }

        public string? SessionJson { get; init; }

        public KustoGatewayRecordedSessionSummary[] Sessions { get; init; } = [];

        public KustoGatewayRecordedSessionSummary? Summary { get; init; }

        public Guid ValueId { get; init; }

        public int Version { get; init; }
    }

    public sealed class KustoGatewayRecordedExecutionStart
    {
        public string? ClusterUri { get; init; }

        public string DatabaseName { get; init; } = string.Empty;

        public Guid DocumentId { get; init; }

        public string DocumentTitle { get; init; } = string.Empty;

        public Guid PeriodId { get; init; }

        public KustoGatewayPredicateInterest[] PredicateInterests { get; init; } = [];

        public string QueryText { get; init; } = string.Empty;

        public KustoGatewayRecordedRelation? Relation { get; init; }

        public DateTimeOffset StartedAtUtc { get; init; }

        public int TargetKind { get; init; }
    }

    public sealed class KustoGatewayRecordedExecutionCompletion
    {
        public DateTimeOffset CompletedAtUtc { get; init; }

        public string? ErrorMessage { get; init; }

        public KustoGatewayQueryResponse? Result { get; init; }

        public int Status { get; init; }
    }

    public sealed class KustoGatewayPredicateInterest
    {
        public string ColumnName { get; init; } = string.Empty;

        public int LiteralLength { get; init; }

        public int LiteralStart { get; init; }

        public string TypeName { get; init; } = string.Empty;

        public string Value { get; init; } = string.Empty;
    }

    public sealed class KustoGatewayRecordedRelation
    {
        public KustoGatewaySourceColumnLineage[] Columns { get; init; } = [];

        public bool IsComposable { get; init; }

        public string SourceTableName { get; init; } = string.Empty;
    }

    public sealed class KustoGatewaySourceColumnLineage
    {
        public string ResultColumnName { get; init; } = string.Empty;

        public string SourceColumnName { get; init; } = string.Empty;
    }

    public sealed class KustoGatewayRecordingPeriod
    {
        public Guid Id { get; init; }

        public Guid SessionId { get; init; }

        public DateTimeOffset StartedAtUtc { get; init; }

        public DateTimeOffset? StoppedAtUtc { get; init; }
    }

    public sealed class KustoGatewayRecordedSessionSummary
    {
        public DateTimeOffset CreatedAtUtc { get; init; }

        public int ExecutionCount { get; init; }

        public Guid Id { get; init; }

        public DateTimeOffset LastUpdatedAtUtc { get; init; }

        public string Name { get; init; } = string.Empty;

        public long StoredBytes { get; init; }
    }

    public sealed class KustoGatewayRecordedValueCoordinate
    {
        public int ColumnOrdinal { get; init; }

        public Guid ExecutionId { get; init; }

        public int RowOrdinal { get; init; }

        public int TableOrdinal { get; init; }
    }

    public sealed class KustoGatewayRecordedMark
    {
        public KustoGatewayRecordedValueCoordinate Coordinate { get; init; } = new();

        public DateTimeOffset CreatedAtUtc { get; init; }

        public Guid Id { get; init; }

        public int Kind { get; init; }

        public Guid SessionId { get; init; }
    }

    public sealed class KustoGatewayRecordedInterest
    {
        public string CanonicalValue { get; init; } = string.Empty;

        public string ColumnName { get; init; } = string.Empty;

        public KustoGatewayRecordedValueCoordinate? Coordinate { get; init; }

        public Guid DeclaredExecutionId { get; init; }

        public Guid Id { get; init; }

        public bool IsNull { get; init; }

        public bool IsSuppressed { get; init; }

        public int? LiteralLength { get; init; }

        public int? LiteralStart { get; init; }

        public Guid? MarkId { get; init; }

        public Guid SessionId { get; init; }

        public int Source { get; init; }

        public string TypeName { get; init; } = string.Empty;
    }
}

#pragma warning restore SA1602, SA1601, SA1600, SA1402, MA0048, CS1591
