using OpenKustoExplorer.Application.Connections;
using OpenKustoExplorer.Application.Language;
using OpenKustoExplorer.Application.Sessions;
using static OpenKustoExplorer.Kusto.Gateway.V1.KustoGatewayContracts;

namespace OpenKustoExplorer.Kusto.Gateway.V1;

#pragma warning disable CS1591, MA0048, SA1600, SA1601

public static partial class KustoGatewayMapper
{
    public static void ValidateRecordingRequest(KustoGatewayRecordingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureVersion(request.Version);
        EnsureOperationId(request.OperationId);
        if (!Enum.IsDefined(request.OperationKind))
        {
            throw new InvalidDataException("The recorded-session operation kind is invalid.");
        }
    }

    public static void ValidateRecordingResponse(KustoGatewayRecordingResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        EnsureVersion(response.Version);
    }

    public static KustoGatewayRecordedExecutionStart ToGatewayRecordedExecutionStart(
        KustoRecordedExecutionStart execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        return new KustoGatewayRecordedExecutionStart
        {
            ClusterUri = execution.Target.ClusterUri?.AbsoluteUri,
            DatabaseName = execution.Target.DatabaseName,
            DocumentId = execution.DocumentId,
            DocumentTitle = execution.DocumentTitle,
            PeriodId = execution.PeriodId,
            PredicateInterests = execution.PredicateInterests.Select(interest => new KustoGatewayPredicateInterest
            {
                ColumnName = interest.ColumnName,
                LiteralLength = interest.LiteralLength,
                LiteralStart = interest.LiteralStart,
                TypeName = interest.TypeName,
                Value = interest.Value,
            }).ToArray(),
            QueryText = execution.QueryText,
            Relation = execution.Relation is null ? null : ToGatewayRecordedRelation(execution.Relation),
            StartedAtUtc = execution.StartedAtUtc,
            TargetKind = (int)execution.Target.Kind,
        };
    }

    public static KustoRecordedExecutionStart ToDomainRecordedExecutionStart(
        KustoGatewayRecordedExecutionStart execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        KustoDataSourceKind targetKind = (KustoDataSourceKind)execution.TargetKind;
        if (!Enum.IsDefined(targetKind))
        {
            throw new InvalidDataException("The recorded target kind is invalid.");
        }

        KustoDataSourceTarget target = targetKind switch
        {
            KustoDataSourceKind.Adx => KustoDataSourceTarget.CreateAdx(
                ParseClusterUri(execution.ClusterUri ?? string.Empty),
                execution.DatabaseName),
            KustoDataSourceKind.Localhost => KustoDataSourceTarget.CreateLocalhost(execution.DatabaseName),
            _ => throw new InvalidDataException("The recorded target kind is invalid."),
        };
        KustoGatewayPredicateInterest[] predicateInterests = execution.PredicateInterests
            ?? throw new InvalidDataException("The predicate-interest collection is missing.");
        return new KustoRecordedExecutionStart(
            execution.PeriodId,
            execution.DocumentId,
            execution.DocumentTitle,
            target,
            execution.QueryText,
            execution.StartedAtUtc,
            predicateInterests.Select(interest => new KustoPredicateInterest(
                interest.ColumnName,
                interest.TypeName,
                interest.Value,
                interest.LiteralStart,
                interest.LiteralLength)),
            execution.Relation is null ? null : ToDomainRecordedRelation(execution.Relation));
    }

    public static KustoGatewayRecordedExecutionCompletion ToGatewayRecordedExecutionCompletion(
        KustoRecordedExecutionCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        return new KustoGatewayRecordedExecutionCompletion
        {
            CompletedAtUtc = completion.CompletedAtUtc,
            ErrorMessage = completion.ErrorMessage,
            Result = completion.Result is null ? null : ToGatewayQueryResponse(completion.Result),
            Status = (int)completion.Status,
        };
    }

    public static KustoRecordedExecutionCompletion ToDomainRecordedExecutionCompletion(
        KustoGatewayRecordedExecutionCompletion completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        KustoRecordedExecutionStatus status = (KustoRecordedExecutionStatus)completion.Status;
        if (!Enum.IsDefined(status))
        {
            throw new InvalidDataException("The recorded execution status is invalid.");
        }

        return new KustoRecordedExecutionCompletion(
            status,
            completion.CompletedAtUtc,
            completion.Result is null ? null : ToDomainResult(completion.Result),
            completion.ErrorMessage);
    }

    public static KustoGatewayRecordingPeriod ToGatewayRecordingPeriod(KustoRecordingPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return new KustoGatewayRecordingPeriod
        {
            Id = period.Id,
            SessionId = period.SessionId,
            StartedAtUtc = period.StartedAtUtc,
            StoppedAtUtc = period.StoppedAtUtc,
        };
    }

    public static KustoRecordingPeriod ToDomainRecordingPeriod(KustoGatewayRecordingPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        return new KustoRecordingPeriod(
            period.Id,
            period.SessionId,
            period.StartedAtUtc,
            period.StoppedAtUtc);
    }

    public static KustoGatewayRecordedSessionSummary ToGatewayRecordedSessionSummary(
        KustoRecordedSessionSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new KustoGatewayRecordedSessionSummary
        {
            CreatedAtUtc = summary.CreatedAtUtc,
            ExecutionCount = summary.ExecutionCount,
            Id = summary.Id,
            LastUpdatedAtUtc = summary.LastUpdatedAtUtc,
            Name = summary.Name,
            StoredBytes = summary.StoredBytes,
        };
    }

    public static KustoRecordedSessionSummary ToDomainRecordedSessionSummary(
        KustoGatewayRecordedSessionSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return new KustoRecordedSessionSummary(
            summary.Id,
            summary.Name,
            summary.CreatedAtUtc,
            summary.LastUpdatedAtUtc,
            summary.ExecutionCount,
            summary.StoredBytes);
    }

    public static KustoGatewayRecordedValueCoordinate ToGatewayRecordedValueCoordinate(
        KustoRecordedValueCoordinate coordinate)
    {
        ArgumentNullException.ThrowIfNull(coordinate);
        return new KustoGatewayRecordedValueCoordinate
        {
            ColumnOrdinal = coordinate.ColumnOrdinal,
            ExecutionId = coordinate.ExecutionId,
            RowOrdinal = coordinate.RowOrdinal,
            TableOrdinal = coordinate.TableOrdinal,
        };
    }

    public static KustoRecordedValueCoordinate ToDomainRecordedValueCoordinate(
        KustoGatewayRecordedValueCoordinate coordinate)
    {
        ArgumentNullException.ThrowIfNull(coordinate);
        return new KustoRecordedValueCoordinate(
            coordinate.ExecutionId,
            coordinate.TableOrdinal,
            coordinate.RowOrdinal,
            coordinate.ColumnOrdinal);
    }

    public static KustoGatewayRecordedMark ToGatewayRecordedMark(KustoRecordedMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        return new KustoGatewayRecordedMark
        {
            Coordinate = ToGatewayRecordedValueCoordinate(mark.Coordinate),
            CreatedAtUtc = mark.CreatedAtUtc,
            Id = mark.Id,
            Kind = (int)mark.Kind,
            SessionId = mark.SessionId,
        };
    }

    public static KustoRecordedMark ToDomainRecordedMark(KustoGatewayRecordedMark mark)
    {
        ArgumentNullException.ThrowIfNull(mark);
        KustoRecordedMarkKind kind = (KustoRecordedMarkKind)mark.Kind;
        if (!Enum.IsDefined(kind))
        {
            throw new InvalidDataException("The recorded mark kind is invalid.");
        }

        return new KustoRecordedMark(
            mark.Id,
            mark.SessionId,
            kind,
            ToDomainRecordedValueCoordinate(mark.Coordinate),
            mark.CreatedAtUtc);
    }

    public static KustoGatewayRecordedInterest ToGatewayRecordedInterest(KustoRecordedInterest interest)
    {
        ArgumentNullException.ThrowIfNull(interest);
        return new KustoGatewayRecordedInterest
        {
            CanonicalValue = interest.Identity.CanonicalValue,
            ColumnName = interest.ColumnName,
            Coordinate = interest.Coordinate is null
                ? null
                : ToGatewayRecordedValueCoordinate(interest.Coordinate),
            DeclaredExecutionId = interest.DeclaredExecutionId,
            Id = interest.Id,
            IsNull = interest.Identity.IsNull,
            IsSuppressed = interest.IsSuppressed,
            LiteralLength = interest.LiteralLength,
            LiteralStart = interest.LiteralStart,
            MarkId = interest.MarkId,
            SessionId = interest.SessionId,
            Source = (int)interest.Source,
            TypeName = interest.Identity.TypeName,
        };
    }

    public static KustoRecordedInterest ToDomainRecordedInterest(KustoGatewayRecordedInterest interest)
    {
        ArgumentNullException.ThrowIfNull(interest);
        KustoRecordedInterestSource source = (KustoRecordedInterestSource)interest.Source;
        if (!Enum.IsDefined(source))
        {
            throw new InvalidDataException("The recorded interest source is invalid.");
        }

        KustoRecordedValueIdentity identity = new(
            interest.TypeName,
            interest.CanonicalValue,
            interest.IsNull);
        KustoRecordedValueCoordinate? coordinate = interest.Coordinate is null
            ? null
            : ToDomainRecordedValueCoordinate(interest.Coordinate);
        return new KustoRecordedInterest(
            interest.Id,
            interest.SessionId,
            interest.DeclaredExecutionId,
            source,
            interest.ColumnName,
            identity,
            coordinate,
            interest.LiteralStart,
            interest.LiteralLength,
            interest.IsSuppressed,
            interest.MarkId);
    }

    private static KustoGatewayRecordedRelation ToGatewayRecordedRelation(
        KustoRecordedRelationDescriptor relation)
    {
        return new KustoGatewayRecordedRelation
        {
            Columns = relation.Columns.Select(column => new KustoGatewaySourceColumnLineage
            {
                ResultColumnName = column.ResultColumnName,
                SourceColumnName = column.SourceColumnName,
            }).ToArray(),
            IsComposable = relation.IsComposable,
            SourceTableName = relation.SourceTableName,
        };
    }

    private static KustoRecordedRelationDescriptor ToDomainRecordedRelation(
        KustoGatewayRecordedRelation relation)
    {
        KustoGatewaySourceColumnLineage[] columns = relation.Columns
            ?? throw new InvalidDataException("The recorded relation columns are missing.");
        return new KustoRecordedRelationDescriptor(
            relation.SourceTableName,
            relation.IsComposable,
            columns.Select(column => new KustoSourceColumnLineage(
                column.ResultColumnName,
                column.SourceColumnName)));
    }
}

#pragma warning restore SA1601, SA1600, MA0048, CS1591
