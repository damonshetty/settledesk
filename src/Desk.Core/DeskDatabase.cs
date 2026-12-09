using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Desk.Core;

public sealed class DeskDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();
    private SqliteTransaction? _openTransaction;
    public string Path { get; }
    public bool ReadOnly { get; }

    private DeskDatabase(SqliteConnection connection, string path, bool readOnly)
    {
        _connection = connection;
        Path = path;
        ReadOnly = readOnly;
    }

    public static DeskDatabase Open(string path)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();
        return new DeskDatabase(connection, path, false);
    }

    public static DeskDatabase OpenReadOnly(string path)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Shared
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();
        return new DeskDatabase(connection, path, true);
    }

    public void Migrate()
    {
        lock (_gate)
        {
            Exec("""
                CREATE TABLE IF NOT EXISTS meta (
                  key TEXT PRIMARY KEY,
                  value TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS trades (
                  id TEXT PRIMARY KEY,
                  trade_ref TEXT NOT NULL,
                  side TEXT NOT NULL,
                  symbol TEXT NOT NULL,
                  instrument_name TEXT NOT NULL,
                  quantity REAL NOT NULL,
                  price REAL NOT NULL,
                  currency TEXT NOT NULL,
                  consideration REAL NOT NULL,
                  counterparty_id TEXT NOT NULL,
                  counterparty_name TEXT NOT NULL,
                  trade_date TEXT NOT NULL,
                  settlement_date TEXT NOT NULL,
                  cutoff_utc TEXT NOT NULL,
                  label TEXT NOT NULL,
                  split TEXT NOT NULL,
                  noise TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS messages (
                  id TEXT PRIMARY KEY,
                  trade_id TEXT NOT NULL,
                  seq INTEGER NOT NULL,
                  type TEXT NOT NULL,
                  status_code TEXT NOT NULL,
                  sent_utc TEXT NOT NULL,
                  body TEXT NOT NULL,
                  fields_json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS ssis (
                  counterparty_id TEXT NOT NULL,
                  counterparty_name TEXT NOT NULL,
                  currency TEXT NOT NULL,
                  place TEXT NOT NULL,
                  account TEXT NOT NULL,
                  agent_code TEXT NOT NULL,
                  PRIMARY KEY (counterparty_id, currency)
                );
                CREATE TABLE IF NOT EXISTS positions (
                  id TEXT PRIMARY KEY,
                  trade_id TEXT NOT NULL,
                  securities REAL NOT NULL,
                  cash REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS holidays (
                  symbol TEXT NOT NULL,
                  holiday_date TEXT NOT NULL,
                  calendar_name TEXT NOT NULL,
                  PRIMARY KEY (symbol, holiday_date)
                );
                CREATE TABLE IF NOT EXISTS runbooks (
                  reason_code TEXT PRIMARY KEY,
                  title TEXT NOT NULL,
                  body TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS scores (
                  trade_id TEXT PRIMARY KEY,
                  rule_reason TEXT NULL,
                  fail_risk REAL NOT NULL,
                  predicted_fail INTEGER NOT NULL,
                  feature_json TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS assessments (
                  trade_id TEXT PRIMARY KEY,
                  reason_code TEXT NULL,
                  refused INTEGER NOT NULL,
                  summary TEXT NOT NULL,
                  draft TEXT NOT NULL,
                  citations_json TEXT NOT NULL,
                  guard_status TEXT NOT NULL,
                  injection_ignored INTEGER NOT NULL,
                  provider TEXT NOT NULL,
                  prompt_version TEXT NOT NULL,
                  prompt_sha TEXT NOT NULL,
                  model_version TEXT NOT NULL,
                  diagnosed_utc TEXT NOT NULL,
                  fallback_reason TEXT NULL,
                  estimated_usd TEXT NULL,
                  input_tokens INTEGER NULL,
                  output_tokens INTEGER NULL
                );
                CREATE TABLE IF NOT EXISTS draft_usage (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  at_utc TEXT NOT NULL,
                  trade_id TEXT NOT NULL,
                  provider TEXT NOT NULL,
                  input_tokens INTEGER NULL,
                  output_tokens INTEGER NULL,
                  estimated_usd TEXT NOT NULL,
                  usage_missing INTEGER NOT NULL,
                  fallback_reason TEXT NULL
                );
                CREATE TABLE IF NOT EXISTS governance_log (
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  at_utc TEXT NOT NULL,
                  actor TEXT NOT NULL,
                  action TEXT NOT NULL,
                  trade_id TEXT NOT NULL,
                  prompt_version TEXT NOT NULL,
                  model_version TEXT NOT NULL,
                  provider TEXT NOT NULL,
                  evidence_json TEXT NOT NULL,
                  detail_json TEXT NOT NULL
                );
                CREATE TRIGGER IF NOT EXISTS governance_log_no_update
                BEFORE UPDATE ON governance_log
                BEGIN
                  SELECT RAISE(ABORT, 'governance_log is append-only');
                END;
                CREATE TRIGGER IF NOT EXISTS governance_log_no_delete
                BEFORE DELETE ON governance_log
                BEGIN
                  SELECT RAISE(ABORT, 'governance_log is append-only');
                END;
                """);
            EnsureColumn("assessments", "fallback_reason", "TEXT NULL");
            EnsureColumn("assessments", "estimated_usd", "TEXT NULL");
            EnsureColumn("assessments", "input_tokens", "INTEGER NULL");
            EnsureColumn("assessments", "output_tokens", "INTEGER NULL");
        }
    }

    private void EnsureColumn(string table, string column, string type)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(" + table + ")";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        reader.Close();
        Exec("ALTER TABLE " + table + " ADD COLUMN " + column + " " + type);
    }

    public int CountTrades()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM trades";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public string? GetMeta(string key)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT value FROM meta WHERE key = $key";
            command.Parameters.AddWithValue("$key", key);
            return command.ExecuteScalar() as string;
        }
    }

    public void SetMeta(string key, string value)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO meta (key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value
                """;
            command.Parameters.AddWithValue("$key", key);
            command.Parameters.AddWithValue("$value", value);
            command.ExecuteNonQuery();
        }
    }

    public void InsertBook(SeedBook book)
    {
        lock (_gate)
        {
            using var tx = _connection.BeginTransaction();
            _openTransaction = tx;
            try
            {
            InsertBookCore(book);
            tx.Commit();
            }
            finally
            {
                _openTransaction = null;
            }
        }
    }

    private void InsertBookCore(SeedBook book)
    {
            foreach (var ssi in book.Ssis)
            {
                Exec("""
                    INSERT INTO ssis (counterparty_id, counterparty_name, currency, place, account, agent_code)
                    VALUES ($cp, $name, $ccy, $place, $account, $agent)
                    """,
                    ("$cp", ssi.CounterpartyId),
                    ("$name", ssi.CounterpartyName),
                    ("$ccy", ssi.Currency),
                    ("$place", ssi.Place),
                    ("$account", ssi.Account),
                    ("$agent", ssi.AgentCode));
            }
            foreach (var holiday in book.Holidays)
            {
                Exec("""
                    INSERT INTO holidays (symbol, holiday_date, calendar_name) VALUES ($symbol, $date, $calendar)
                    """,
                    ("$symbol", holiday.Symbol),
                    ("$date", holiday.HolidayDate),
                    ("$calendar", holiday.CalendarName));
            }
            foreach (var runbook in book.Runbooks)
            {
                Exec("""
                    INSERT INTO runbooks (reason_code, title, body) VALUES ($code, $title, $body)
                    """,
                    ("$code", runbook.ReasonCode),
                    ("$title", runbook.Title),
                    ("$body", runbook.Body));
            }
            foreach (var trade in book.Trades)
            {
                Exec("""
                    INSERT INTO trades (
                      id, trade_ref, side, symbol, instrument_name, quantity, price, currency, consideration,
                      counterparty_id, counterparty_name, trade_date, settlement_date, cutoff_utc, label, split, noise)
                    VALUES (
                      $id, $ref, $side, $symbol, $name, $qty, $price, $ccy, $consideration,
                      $cp, $cpName, $tradeDate, $settle, $cutoff, $label, $split, $noise)
                    """,
                    ("$id", trade.Id),
                    ("$ref", trade.TradeRef),
                    ("$side", trade.Side),
                    ("$symbol", trade.Symbol),
                    ("$name", trade.InstrumentName),
                    ("$qty", trade.Quantity),
                    ("$price", trade.Price),
                    ("$ccy", trade.Currency),
                    ("$consideration", trade.Consideration),
                    ("$cp", trade.CounterpartyId),
                    ("$cpName", trade.CounterpartyName),
                    ("$tradeDate", trade.TradeDate),
                    ("$settle", trade.SettlementDate),
                    ("$cutoff", trade.CutoffUtc),
                    ("$label", trade.Label),
                    ("$split", trade.Split),
                    ("$noise", trade.Noise));
            }
            foreach (var position in book.Positions)
            {
                Exec("""
                    INSERT INTO positions (id, trade_id, securities, cash) VALUES ($id, $trade, $sec, $cash)
                    """,
                    ("$id", position.Id),
                    ("$trade", position.TradeId),
                    ("$sec", position.Securities),
                    ("$cash", position.Cash));
            }
            foreach (var message in book.Messages)
            {
                Exec("""
                    INSERT INTO messages (id, trade_id, seq, type, status_code, sent_utc, body, fields_json)
                    VALUES ($id, $trade, $seq, $type, $status, $sent, $body, $fields)
                    """,
                    ("$id", message.Id),
                    ("$trade", message.TradeId),
                    ("$seq", message.Seq),
                    ("$type", message.Type),
                    ("$status", message.StatusCode),
                    ("$sent", message.SentUtc),
                    ("$body", message.Body),
                    ("$fields", JsonSerializer.Serialize(message.Fields, JsonOpts.Web)));
            }
    }

    public List<string> ListTradeIds()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT id FROM trades ORDER BY id";
            using var reader = command.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }
            return ids;
        }
    }

    public (string Label, string Split) ReadLabel(string tradeId)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT label, split FROM trades WHERE id = $id";
            command.Parameters.AddWithValue("$id", tradeId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                throw new InvalidOperationException($"Unknown trade {tradeId}.");
            }
            return (reader.GetString(0), reader.GetString(1));
        }
    }

    public EvidenceBundle? BuildTradeEvidence(string tradeId, bool includeRunbooks)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT id, trade_ref, side, symbol, instrument_name, quantity, price, currency, consideration,
                       counterparty_id, counterparty_name, trade_date, settlement_date, cutoff_utc
                FROM trades WHERE id = $id
                """;
            command.Parameters.AddWithValue("$id", tradeId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }
            var bundle = new EvidenceBundle
            {
                Trade = new TradeFact
                {
                    Id = reader.GetString(0),
                    TradeRef = reader.GetString(1),
                    Side = reader.GetString(2),
                    Symbol = reader.GetString(3),
                    InstrumentName = reader.GetString(4),
                    Quantity = reader.GetDouble(5),
                    Price = reader.GetDouble(6),
                    Currency = reader.GetString(7),
                    Consideration = reader.GetDouble(8),
                    CounterpartyId = reader.GetString(9),
                    CounterpartyName = reader.GetString(10),
                    TradeDate = reader.GetString(11),
                    SettlementDate = reader.GetString(12),
                    CutoffUtc = reader.GetString(13)
                }
            };
            reader.Close();
            bundle.Messages = ReadMessages(tradeId);
            bundle.SsiOnFile = ReadSsi(bundle.Trade.CounterpartyId, bundle.Trade.Currency) ?? new SsiFact
            {
                CounterpartyId = bundle.Trade.CounterpartyId,
                Currency = bundle.Trade.Currency
            };
            bundle.Position = ReadPosition(tradeId);
            bundle.Holiday = ReadHoliday(bundle.Trade.Symbol, bundle.Trade.SettlementDate);
            if (includeRunbooks)
            {
                bundle.Runbooks = ListRunbooks();
            }
            return bundle;
        }
    }

    public SsiFact? ReadSsi(string counterpartyId, string currency)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT counterparty_id, counterparty_name, currency, place, account, agent_code
                FROM ssis WHERE counterparty_id = $cp AND currency = $ccy
                """;
            command.Parameters.AddWithValue("$cp", counterpartyId);
            command.Parameters.AddWithValue("$ccy", currency);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }
            return new SsiFact
            {
                CounterpartyId = reader.GetString(0),
                CounterpartyName = reader.GetString(1),
                Currency = reader.GetString(2),
                Place = reader.GetString(3),
                Account = reader.GetString(4),
                AgentCode = reader.GetString(5)
            };
        }
    }

    public RunbookFact? ReadRunbook(string reasonCode)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT reason_code, title, body FROM runbooks WHERE reason_code = $code";
            command.Parameters.AddWithValue("$code", reasonCode);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }
            return new RunbookFact
            {
                ReasonCode = reader.GetString(0),
                Title = reader.GetString(1),
                Body = reader.GetString(2)
            };
        }
    }

    public List<RunbookFact> ListRunbooks()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT reason_code, title, body FROM runbooks ORDER BY reason_code";
            using var reader = command.ExecuteReader();
            var list = new List<RunbookFact>();
            while (reader.Read())
            {
                list.Add(new RunbookFact
                {
                    ReasonCode = reader.GetString(0),
                    Title = reader.GetString(1),
                    Body = reader.GetString(2)
                });
            }
            return list;
        }
    }

    public void UpsertScore(string tradeId, string? ruleReason, double failRisk, bool predicted, string featureJson)
    {
        lock (_gate)
        {
            Exec("""
                INSERT INTO scores (trade_id, rule_reason, fail_risk, predicted_fail, feature_json)
                VALUES ($id, $rule, $risk, $predicted, $features)
                ON CONFLICT(trade_id) DO UPDATE SET
                  rule_reason = excluded.rule_reason,
                  fail_risk = excluded.fail_risk,
                  predicted_fail = excluded.predicted_fail,
                  feature_json = excluded.feature_json
                """,
                ("$id", tradeId),
                ("$rule", (object?)ruleReason ?? DBNull.Value),
                ("$risk", failRisk),
                ("$predicted", predicted ? 1 : 0),
                ("$features", featureJson));
        }
    }

    public void UpsertAssessment(StoredAssessment assessment)
    {
        lock (_gate)
        {
            Exec("""
                INSERT INTO assessments (
                  trade_id, reason_code, refused, summary, draft, citations_json, guard_status,
                  injection_ignored, provider, prompt_version, prompt_sha, model_version, diagnosed_utc,
                  fallback_reason, estimated_usd, input_tokens, output_tokens)
                VALUES (
                  $id, $reason, $refused, $summary, $draft, $citations, $guard,
                  $injection, $provider, $prompt, $sha, $model, $at,
                  $fallback, $usd, $input, $output)
                ON CONFLICT(trade_id) DO UPDATE SET
                  reason_code = excluded.reason_code,
                  refused = excluded.refused,
                  summary = excluded.summary,
                  draft = excluded.draft,
                  citations_json = excluded.citations_json,
                  guard_status = excluded.guard_status,
                  injection_ignored = excluded.injection_ignored,
                  provider = excluded.provider,
                  prompt_version = excluded.prompt_version,
                  prompt_sha = excluded.prompt_sha,
                  model_version = excluded.model_version,
                  diagnosed_utc = excluded.diagnosed_utc,
                  fallback_reason = excluded.fallback_reason,
                  estimated_usd = excluded.estimated_usd,
                  input_tokens = excluded.input_tokens,
                  output_tokens = excluded.output_tokens
                """,
                ("$id", assessment.TradeId),
                ("$reason", (object?)assessment.ReasonCode ?? DBNull.Value),
                ("$refused", assessment.Refused ? 1 : 0),
                ("$summary", assessment.Summary),
                ("$draft", assessment.Draft),
                ("$citations", JsonSerializer.Serialize(assessment.Citations, JsonOpts.Web)),
                ("$guard", assessment.GuardStatus),
                ("$injection", assessment.InjectionIgnored ? 1 : 0),
                ("$provider", assessment.Provider),
                ("$prompt", assessment.PromptVersion),
                ("$sha", assessment.PromptSha),
                ("$model", assessment.ModelVersion),
                ("$at", assessment.DiagnosedUtc),
                ("$fallback", (object?)assessment.FallbackReason ?? DBNull.Value),
                ("$usd", (object?)assessment.EstimatedUsd ?? DBNull.Value),
                ("$input", assessment.InputTokens.HasValue ? assessment.InputTokens.Value : DBNull.Value),
                ("$output", assessment.OutputTokens.HasValue ? assessment.OutputTokens.Value : DBNull.Value));
        }
    }

    public int CountAssessments()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM assessments";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    public StoredAssessment? ReadAssessment(string tradeId)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = AssessmentSelect + " WHERE trade_id = $id";
            command.Parameters.AddWithValue("$id", tradeId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadAssessment(reader) : null;
        }
    }

    public List<StoredAssessment> ListAssessments()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = AssessmentSelect + " ORDER BY trade_id";
            using var reader = command.ExecuteReader();
            var list = new List<StoredAssessment>();
            while (reader.Read())
            {
                list.Add(ReadAssessment(reader));
            }
            return list;
        }
    }

    public void AppendGovernance(GovernanceEntry entry)
    {
        lock (_gate)
        {
            Exec("""
                INSERT INTO governance_log (
                  at_utc, actor, action, trade_id, prompt_version, model_version, provider, evidence_json, detail_json)
                VALUES ($at, $actor, $action, $trade, $prompt, $model, $provider, $evidence, $detail)
                """,
                ("$at", entry.AtUtc),
                ("$actor", entry.Actor),
                ("$action", entry.Action),
                ("$trade", entry.TradeId),
                ("$prompt", entry.PromptVersion),
                ("$model", entry.ModelVersion),
                ("$provider", entry.Provider),
                ("$evidence", entry.EvidenceJson),
                ("$detail", entry.DetailJson));
        }
    }

    public List<GovernanceRow> ListGovernance()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT id, at_utc, actor, action, trade_id, prompt_version, model_version, provider, evidence_json, detail_json
                FROM governance_log ORDER BY id DESC
                """;
            using var reader = command.ExecuteReader();
            var list = new List<GovernanceRow>();
            while (reader.Read())
            {
                list.Add(new GovernanceRow
                {
                    Id = reader.GetInt64(0),
                    AtUtc = reader.GetString(1),
                    Actor = reader.GetString(2),
                    Action = reader.GetString(3),
                    TradeId = reader.GetString(4),
                    PromptVersion = reader.GetString(5),
                    ModelVersion = reader.GetString(6),
                    Provider = reader.GetString(7),
                    EvidenceJson = reader.GetString(8),
                    DetailJson = reader.GetString(9)
                });
            }
            return list;
        }
    }

    public Dictionary<string, string> LatestDecisions()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in ListGovernance().OrderBy(r => r.Id))
        {
            if (row.Action is "approve" or "reject")
            {
                map[row.TradeId] = row.Action;
            }
        }
        return map;
    }

    public List<ScoreRow> ListScores()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT t.id, t.trade_ref, t.side, t.symbol, t.instrument_name, t.counterparty_name,
                       t.settlement_date, t.cutoff_utc, t.currency, t.quantity, t.price,
                       s.rule_reason, s.fail_risk, s.predicted_fail, s.feature_json
                FROM trades t
                JOIN scores s ON s.trade_id = t.id
                ORDER BY t.cutoff_utc, s.fail_risk DESC, t.id
                """;
            using var reader = command.ExecuteReader();
            var list = new List<ScoreRow>();
            while (reader.Read())
            {
                list.Add(new ScoreRow
                {
                    Id = reader.GetString(0),
                    TradeRef = reader.GetString(1),
                    Side = reader.GetString(2),
                    Symbol = reader.GetString(3),
                    InstrumentName = reader.GetString(4),
                    CounterpartyName = reader.GetString(5),
                    SettlementDate = reader.GetString(6),
                    CutoffUtc = reader.GetString(7),
                    Currency = reader.GetString(8),
                    Quantity = reader.GetDouble(9),
                    Price = reader.GetDouble(10),
                    RuleReason = reader.IsDBNull(11) ? null : reader.GetString(11),
                    FailRisk = reader.GetDouble(12),
                    PredictedFail = reader.GetInt32(13) == 1,
                    FeatureJson = reader.GetString(14)
                });
            }
            return list;
        }
    }

    private List<MessageFact> ReadMessages(string tradeId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT id, type, status_code, sent_utc, body, fields_json
            FROM messages WHERE trade_id = $id ORDER BY sent_utc, seq, id
            """;
        command.Parameters.AddWithValue("$id", tradeId);
        using var reader = command.ExecuteReader();
        var list = new List<MessageFact>();
        while (reader.Read())
        {
            list.Add(new MessageFact
            {
                Id = reader.GetString(0),
                Type = reader.GetString(1),
                StatusCode = reader.GetString(2),
                SentUtc = reader.GetString(3),
                Body = reader.GetString(4),
                Fields = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(5), JsonOpts.Web) ?? new()
            });
        }
        return list;
    }

    private PositionFact ReadPosition(string tradeId)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT id, securities, cash FROM positions WHERE trade_id = $id";
        command.Parameters.AddWithValue("$id", tradeId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return new PositionFact { Id = tradeId + "-POS" };
        }
        return new PositionFact
        {
            Id = reader.GetString(0),
            Securities = reader.GetDouble(1),
            Cash = reader.GetDouble(2)
        };
    }

    private HolidayFact ReadHoliday(string symbol, string date)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            SELECT calendar_name FROM holidays WHERE symbol = $symbol AND holiday_date = $date
            """;
        command.Parameters.AddWithValue("$symbol", symbol);
        command.Parameters.AddWithValue("$date", date);
        var calendar = command.ExecuteScalar() as string;
        return new HolidayFact
        {
            IsHoliday = calendar is not null,
            CalendarName = calendar ?? EvidenceFacts.CalendarName,
            Symbol = symbol,
            Date = date
        };
    }

    private static StoredAssessment ReadAssessment(SqliteDataReader reader) => new()
    {
        TradeId = reader.GetString(0),
        ReasonCode = reader.IsDBNull(1) ? null : reader.GetString(1),
        Refused = reader.GetInt32(2) == 1,
        Summary = reader.GetString(3),
        Draft = reader.GetString(4),
        Citations = JsonSerializer.Deserialize<List<string>>(reader.GetString(5), JsonOpts.Web) ?? [],
        GuardStatus = reader.GetString(6),
        InjectionIgnored = reader.GetInt32(7) == 1,
        Provider = reader.GetString(8),
        PromptVersion = reader.GetString(9),
        PromptSha = reader.GetString(10),
        ModelVersion = reader.GetString(11),
        DiagnosedUtc = reader.GetString(12),
        FallbackReason = reader.FieldCount > 13 && !reader.IsDBNull(13) ? reader.GetString(13) : null,
        EstimatedUsd = reader.FieldCount > 14 && !reader.IsDBNull(14) ? reader.GetString(14) : null,
        InputTokens = reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetInt64(15) : null,
        OutputTokens = reader.FieldCount > 16 && !reader.IsDBNull(16) ? reader.GetInt64(16) : null
    };

    private const string AssessmentSelect = """
        SELECT trade_id, reason_code, refused, summary, draft, citations_json, guard_status,
               injection_ignored, provider, prompt_version, prompt_sha, model_version, diagnosed_utc,
               fallback_reason, estimated_usd, input_tokens, output_tokens
        FROM assessments
        """;

    public void AppendUsage(DraftUsageRow row)
    {
        lock (_gate)
        {
            Exec("""
                INSERT INTO draft_usage (
                  at_utc, trade_id, provider, input_tokens, output_tokens, estimated_usd, usage_missing, fallback_reason)
                VALUES ($at, $trade, $provider, $input, $output, $usd, $missing, $fallback)
                """,
                ("$at", row.AtUtc),
                ("$trade", row.TradeId),
                ("$provider", row.Provider),
                ("$input", row.InputTokens.HasValue ? row.InputTokens.Value : DBNull.Value),
                ("$output", row.OutputTokens.HasValue ? row.OutputTokens.Value : DBNull.Value),
                ("$usd", row.EstimatedUsd),
                ("$missing", row.UsageMissing ? 1 : 0),
                ("$fallback", (object?)row.FallbackReason ?? DBNull.Value));
        }
    }

    public (decimal Usd, long InputTokens, long OutputTokens) SumUsageSince(string dayPrefix)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT estimated_usd, input_tokens, output_tokens
                FROM draft_usage
                WHERE at_utc >= $day
                """;
            command.Parameters.AddWithValue("$day", dayPrefix);
            using var reader = command.ExecuteReader();
            decimal usd = 0m;
            long input = 0;
            long output = 0;
            while (reader.Read())
            {
                usd += decimal.Parse(reader.GetString(0), CultureInfo.InvariantCulture);
                if (!reader.IsDBNull(1))
                {
                    input += reader.GetInt64(1);
                }
                if (!reader.IsDBNull(2))
                {
                    output += reader.GetInt64(2);
                }
            }
            return (usd, input, output);
        }
    }

    private void Exec(string sql, params (string Name, object Value)[] parameters)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = _openTransaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class StoredAssessment
{
    public string TradeId { get; set; } = "";
    public string? ReasonCode { get; set; }
    public bool Refused { get; set; }
    public string Summary { get; set; } = "";
    public string Draft { get; set; } = "";
    public List<string> Citations { get; set; } = [];
    public string GuardStatus { get; set; } = "";
    public bool InjectionIgnored { get; set; }
    public string Provider { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public string PromptSha { get; set; } = "";
    public string ModelVersion { get; set; } = "";
    public string DiagnosedUtc { get; set; } = "";
    public string? FallbackReason { get; set; }
    public string? EstimatedUsd { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
}

public sealed class DraftUsageRow
{
    public string AtUtc { get; set; } = "";
    public string TradeId { get; set; } = "";
    public string Provider { get; set; } = "";
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public string EstimatedUsd { get; set; } = "0";
    public bool UsageMissing { get; set; }
    public string? FallbackReason { get; set; }
}

public class GovernanceEntry
{
    public string AtUtc { get; set; } = "";
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string TradeId { get; set; } = "";
    public string PromptVersion { get; set; } = "";
    public string ModelVersion { get; set; } = "";
    public string Provider { get; set; } = "";
    public string EvidenceJson { get; set; } = "[]";
    public string DetailJson { get; set; } = "{}";
}

public sealed class GovernanceRow : GovernanceEntry
{
    public long Id { get; set; }
}

public sealed class ScoreRow
{
    public string Id { get; set; } = "";
    public string TradeRef { get; set; } = "";
    public string Side { get; set; } = "";
    public string Symbol { get; set; } = "";
    public string InstrumentName { get; set; } = "";
    public string CounterpartyName { get; set; } = "";
    public string SettlementDate { get; set; } = "";
    public string CutoffUtc { get; set; } = "";
    public string Currency { get; set; } = "";
    public double Quantity { get; set; }
    public double Price { get; set; }
    public string? RuleReason { get; set; }
    public double FailRisk { get; set; }
    public bool PredictedFail { get; set; }
    public string FeatureJson { get; set; } = "{}";
}
