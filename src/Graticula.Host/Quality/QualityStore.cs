using Graticula.Host.Runs;
using Npgsql;

namespace Graticula.Host.Quality;

/// <summary>The runs of data quality checks — ADR-403 §5.5, migration 181.</summary>
internal sealed class QualityStore(NpgsqlDataSource root) : ItemRunStore(root, "quality_check", "quality_run");
