using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using optimizerDuck.Common.Helpers;
using optimizerDuck.SudModules.Diagnostics.Models;
using optimizerDuck.SudModules.Network.Models;
using optimizerDuck.SudModules.Nvidia.Models;

namespace optimizerDuck.SudModules.Diagnostics.Services;

/// <summary>
///     Exports offline, print-friendly HTML (with embedded Base64 SUDweb logo) and Markdown
///     diagnostic reports for single-capture and Before/After optimization sessions.
/// </summary>
public sealed class DiagnosticReportExporter
{
    private const double OneMibBytes = 1_048_576.0;
    private const int MaxMachineFileNameLength = 48;
    private const string ReportTitle = "SUD Optimizer — Relatório de Diagnóstico Técnico";
    private const string NoFindingsMessage = "Sem problemas críticos ou avisos detetados.";

    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Lazy<string?> _embeddedLogoDataUri = new(
        LoadEmbeddedLogoDataUri,
        LazyThreadSafetyMode.ExecutionAndPublication
    );

    /// <summary>
    ///     Builds a complete Markdown diagnostic report for the provided session, including
    ///     Before/After comparisons when <see cref="DiagnosticSession.After"/> is present.
    /// </summary>
    public string BuildMarkdown(DiagnosticSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var hasAfter = session.After is not null;
        var activeSnapshot = session.After ?? session.Before;
        var comparison = hasAfter
            ? HealthScoreCalculator.Compare(session.Before, session.After!)
            : null;
        var beforeEval = comparison?.BeforeEvaluation ?? HealthScoreCalculator.Evaluate(session.Before);
        var activeEval = comparison?.AfterEvaluation ?? beforeEval;

        var sb = new StringBuilder(4096);

        AppendLine(sb, $"# {ReportTitle}");
        AppendLine(sb);
        AppendLine(sb, $"- **Sessão:** `{EscapeMarkdownInline(session.SessionId)}`");
        AppendLine(sb, $"- **Máquina:** {EscapeMarkdownInline(activeSnapshot.MachineName)}");
        AppendLine(
            sb,
            $"- **Captura Inicial (Antes):** {FormatTimestampPair(session.Before.CapturedAtUtc)}"
        );
        if (hasAfter)
        {
            AppendLine(
                sb,
                $"- **Re-scan (Depois):** {FormatTimestampPair(session.After!.CapturedAtUtc)}"
            );
        }
        else
        {
            AppendLine(
                sb,
                "- **Estado:** Captura inicial (Antes) — ainda não foi capturado um re-scan de Depois."
            );
        }

        AppendLine(sb);
        AppendLine(sb, "## Resumo de Pontuação");
        AppendLine(sb);

        if (hasAfter)
        {
            AppendLine(sb, "| Métrica | Antes | Depois | Delta |");
            AppendLine(sb, "| --- | ---: | ---: | ---: |");
            AppendLine(
                sb,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"| Score Total | {beforeEval.TotalScore}/100 | {activeEval.TotalScore}/100 | {FormatSignedDelta(comparison!.ScoreDelta)} pts |"
                )
            );
            AppendLine(
                sb,
                $"| Semáforo | {FormatTrafficLight(beforeEval.TrafficLight)} | {FormatTrafficLight(activeEval.TrafficLight)} | — |"
            );
        }
        else
        {
            AppendLine(sb, "| Métrica | Score Atual (Antes) |");
            AppendLine(sb, "| --- | ---: |");
            AppendLine(
                sb,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"| Score Total | {beforeEval.TotalScore}/100 |"
                )
            );
            AppendLine(sb, $"| Semáforo | {FormatTrafficLight(beforeEval.TrafficLight)} |");
        }

        AppendLine(sb);
        AppendLine(sb, "## Pontuação por Pilar");
        AppendLine(sb);

        if (hasAfter)
        {
            AppendLine(sb, "| Pilar | Antes | Depois | Máximo |");
            AppendLine(sb, "| --- | ---: | ---: | ---: |");
            for (var i = 0; i < beforeEval.Pillars.Count; i++)
            {
                var beforePillar = beforeEval.Pillars[i];
                var afterPillar = activeEval.Pillars[i];
                AppendLine(
                    sb,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"| {EscapeMarkdownCell(afterPillar.DisplayName)} | {beforePillar.Score} | {afterPillar.Score} | {afterPillar.MaxScore} |"
                    )
                );
            }
        }
        else
        {
            AppendLine(sb, "| Pilar | Antes | Máximo |");
            AppendLine(sb, "| --- | ---: | ---: |");
            foreach (var pillar in beforeEval.Pillars)
            {
                AppendLine(
                    sb,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"| {EscapeMarkdownCell(pillar.DisplayName)} | {pillar.Score} | {pillar.MaxScore} |"
                    )
                );
            }
        }

        if (comparison is not null && comparison.MetricDeltas.Count > 0)
        {
            AppendLine(sb);
            AppendLine(sb, "## Comparação Antes vs Depois (Métricas)");
            AppendLine(sb);
            AppendLine(sb, "| Métrica | Antes | Depois | Estado |");
            AppendLine(sb, "| --- | --- | --- | --- |");
            foreach (var delta in comparison.MetricDeltas)
            {
                var status = delta.Improved ? "Melhorou" : "Sem melhoria";
                AppendLine(
                    sb,
                    $"| {EscapeMarkdownCell(delta.Label)} | {EscapeMarkdownCell(delta.BeforeValue)} | {EscapeMarkdownCell(delta.AfterValue)} | {status} |"
                );
            }
        }

        AppendLine(sb);
        AppendLine(sb, "## Hardware & Sistema");
        AppendLine(sb);
        AppendLine(sb, "| Componente / Métrica | Valor |");
        AppendLine(sb, "| --- | --- |");
        foreach (var (label, value) in BuildHardwareRows(activeSnapshot))
        {
            AppendLine(sb, $"| {EscapeMarkdownCell(label)} | {EscapeMarkdownCell(value)} |");
        }

        AppendLine(sb);
        AppendLine(sb, "## Achados e Recomendações");
        AppendLine(sb);
        if (activeEval.Findings.Count == 0)
        {
            AppendLine(sb, NoFindingsMessage);
        }
        else
        {
            AppendLine(
                sb,
                "| Severidade | Pilar | Penalização | Título | Valor Medido | Benefício Esperado | Ação Recomendada |"
            );
            AppendLine(sb, "| --- | --- | ---: | --- | --- | --- | --- |");
            foreach (var finding in activeEval.Findings)
            {
                AppendLine(
                    sb,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"| {FormatSeverity(finding.Severity)} | {EscapeMarkdownCell(GetPillarDisplayName(finding.Pillar))} | -{finding.PointsDeducted} | {EscapeMarkdownCell(finding.Title)} | {EscapeMarkdownCell(finding.MeasuredValue)} | {EscapeMarkdownCell(finding.ExpectedBenefit)} | {EscapeMarkdownCell(finding.RecommendedAction)} |"
                    )
                );
            }
        }

        var visualApps = activeSnapshot.VisualApps ?? [];
        if (visualApps.Count > 0)
        {
            AppendLine(sb);
            AppendLine(sb, "## Aplicações Visuais Protegidas");
            AppendLine(sb);
            AppendLine(sb, "| Aplicação | Processo | Estado | Impacto |");
            AppendLine(sb, "| --- | --- | --- | --- |");
            foreach (var app in visualApps)
            {
                AppendLine(
                    sb,
                    $"| {EscapeMarkdownCell(app.AppName)} | {EscapeMarkdownCell(app.ProcessName)} | {FormatVisualAppStatus(app)} | {EscapeMarkdownCell(app.ImpactSummary)} |"
                );
            }
        }

        var cpuHogs = activeSnapshot.ActiveCpuHogs ?? [];
        if (cpuHogs.Count > 0)
        {
            AppendLine(sb);
            AppendLine(sb, "## Radar de CPU (Serviços e Tarefas)");
            AppendLine(sb);
            AppendLine(sb, "| Item | Tipo | Categoria | Alvo | Estado | Motivo |");
            AppendLine(sb, "| --- | --- | --- | --- | --- | --- |");
            foreach (var hog in cpuHogs)
            {
                var status = hog.IsActive ? "Ativo" : "Inativo";
                AppendLine(
                    sb,
                    $"| {EscapeMarkdownCell(hog.DisplayName)} | {FormatCpuHogKind(hog.Kind)} | {EscapeMarkdownCell(hog.Category)} | {EscapeMarkdownCell(hog.TargetName)} | {status} | {EscapeMarkdownCell(hog.Reason)} |"
                );
            }
        }

        var duplicateApps = activeSnapshot.DuplicateApps ?? [];
        if (duplicateApps.Count > 0)
        {
            AppendLine(sb);
            AppendLine(sb, "## Aplicações Duplicadas ou em Conflito");
            AppendLine(sb);
            AppendLine(sb, "| Família / Grupo | Entradas Detetadas | Recomendação |");
            AppendLine(sb, "| --- | --- | --- |");
            foreach (var group in duplicateApps)
            {
                var versions = string.Join(", ", group.InstalledVersions ?? []);
                AppendLine(
                    sb,
                    $"| {EscapeMarkdownCell(group.FamilyName)} | {EscapeMarkdownCell(versions)} | {EscapeMarkdownCell(group.Recommendation)} |"
                );
            }
        }

        AppendLine(sb);
        AppendLine(sb, "## Reversibilidade / Caminho de Backup");
        AppendLine(sb);
        AppendLine(
            sb,
            "Todas as alterações suportam reversão usando os backups locais persistidos pela aplicação:"
        );
        AppendLine(sb);
        AppendLine(sb, $"- **Reversão de Otimizações:** `{Shared.RevertDirectory}`");
        AppendLine(sb, $"- **Sessão de Diagnóstico:** `{DiagnosticSessionStore.DefaultSessionPath}`");
        AppendLine(sb, $"- **Reversão do Radar de CPU:** `{CpuHogRadarService.DefaultUndoStorePath}`");

        return sb.ToString();
    }

    /// <summary>
    ///     Builds a self-contained, 100% offline, print-friendly HTML diagnostic report with an
    ///     embedded Base64 logo and strict HTML encoding for all dynamic values.
    /// </summary>
    public string BuildHtml(DiagnosticSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var hasAfter = session.After is not null;
        var activeSnapshot = session.After ?? session.Before;
        var comparison = hasAfter
            ? HealthScoreCalculator.Compare(session.Before, session.After!)
            : null;
        var beforeEval = comparison?.BeforeEvaluation ?? HealthScoreCalculator.Evaluate(session.Before);
        var activeEval = comparison?.AfterEvaluation ?? beforeEval;

        var sb = new StringBuilder(16384);

        AppendLine(sb, "<!DOCTYPE html>");
        AppendLine(sb, "<html lang=\"pt\">");
        AppendLine(sb, "<head>");
        AppendLine(sb, "    <meta charset=\"utf-8\" />");
        AppendLine(
            sb,
            "    <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />"
        );
        AppendLine(
            sb,
            $"    <title>{Encode(ReportTitle)} — {Encode(activeSnapshot.MachineName)}</title>"
        );
        AppendLine(sb, "    <style>");
        AppendLine(sb, InlineCss);
        AppendLine(sb, "    </style>");
        AppendLine(sb, "</head>");
        AppendLine(sb, "<body>");
        AppendLine(sb, "    <div class=\"report-shell\">");

        // Header banner
        AppendLine(sb, "        <header class=\"report-header\">");
        AppendLine(sb, "            <div class=\"brand-row\">");
        if (_embeddedLogoDataUri.Value is { Length: > 0 } logoDataUri)
        {
            AppendLine(
                sb,
                $"                <img class=\"brand-logo\" src=\"{logoDataUri}\" alt=\"SUDweb\" />"
            );
        }
        else
        {
            AppendLine(sb, "                <div class=\"brand-badge\">SUD Optimizer</div>");
        }

        AppendLine(sb, "                <div>");
        AppendLine(sb, $"                    <h1>{Encode(ReportTitle)}</h1>");
        AppendLine(
            sb,
            "                    <p class=\"subtitle\">Relatório técnico 100% offline com métricas verificáveis e caminho de reversão</p>"
        );
        AppendLine(sb, "                </div>");
        AppendLine(sb, "            </div>");
        AppendLine(sb, "            <div class=\"meta-grid\">");
        AppendMetaChip(sb, "Máquina", activeSnapshot.MachineName);
        AppendMetaChip(sb, "Sessão", session.SessionId);
        AppendMetaChip(sb, "Antes", FormatTimestampPair(session.Before.CapturedAtUtc));
        if (hasAfter)
            AppendMetaChip(sb, "Depois", FormatTimestampPair(session.After!.CapturedAtUtc));
        AppendLine(sb, "            </div>");
        AppendLine(sb, "        </header>");

        AppendLine(sb, "        <main class=\"report-body\">");

        // Score hero section
        AppendLine(sb, "            <section class=\"section\">");
        AppendLine(sb, "                <h2>Resumo de Pontuação</h2>");
        if (hasAfter)
        {
            var delta = comparison!.ScoreDelta;
            var deltaClass =
                delta > 0 ? "delta-positive" : delta < 0 ? "delta-negative" : "delta-neutral";

            AppendLine(sb, "                <div class=\"hero-grid\">");
            AppendScoreCard(sb, "Score Inicial (Antes)", beforeEval);
            AppendLine(sb, "                    <div class=\"delta-card\">");
            AppendLine(sb, "                        <span class=\"card-label\">Evolução</span>");
            AppendLine(
                sb,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"                        <div class=\"delta-badge\" data-trend=\"{deltaClass}\">{FormatSignedDelta(delta)} pts</div>"
                )
            );
            AppendLine(
                sb,
                "                        <span class=\"muted-note\">Antes vs Depois</span>"
            );
            AppendLine(sb, "                    </div>");
            AppendScoreCard(sb, "Score Final (Depois)", activeEval);
            AppendLine(sb, "                </div>");
        }
        else
        {
            AppendLine(sb, "                <div class=\"hero-single\">");
            AppendScoreCard(sb, "Score Atual (Antes)", beforeEval);
            AppendLine(
                sb,
                "                    <p class=\"baseline-note\">Ainda não existe um re-scan de <strong>Depois</strong> nesta sessão. Após aplicar as otimizações recomendadas, execute um novo re-scan para gerar a comparação Antes vs Depois.</p>"
            );
            AppendLine(sb, "                </div>");
        }

        AppendLine(sb, "            </section>");

        // Pillars breakdown
        AppendLine(sb, "            <section class=\"section\">");
        AppendLine(sb, "                <h2>Pontuação por Pilar</h2>");
        AppendLine(sb, "                <div class=\"pillar-list\">");
        for (var i = 0; i < beforeEval.Pillars.Count; i++)
        {
            var beforePillar = beforeEval.Pillars[i];
            var afterPillar = activeEval.Pillars[i];
            var percentage = CalculatePercentage(afterPillar.Score, afterPillar.MaxScore);
            var barClass = GetBarToneClass(percentage);
            var scoreLabel = hasAfter
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Antes: {beforePillar.Score}/{beforePillar.MaxScore} · Depois: {afterPillar.Score}/{afterPillar.MaxScore}"
                )
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{beforePillar.Score}/{beforePillar.MaxScore}"
                );

            AppendLine(sb, "                    <div class=\"pillar-row\">");
            AppendLine(sb, "                        <div class=\"pillar-head\">");
            AppendLine(
                sb,
                $"                            <span class=\"pillar-name\">{Encode(afterPillar.DisplayName)}</span>"
            );
            AppendLine(
                sb,
                $"                            <span class=\"pillar-score\">{Encode(scoreLabel)}</span>"
            );
            AppendLine(sb, "                        </div>");
            AppendLine(sb, "                        <div class=\"pillar-track\">");
            AppendLine(
                sb,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"                            <div class=\"pillar-fill {barClass}\" style=\"width: {percentage:0.0}%\"></div>"
                )
            );
            AppendLine(sb, "                        </div>");
            AppendLine(sb, "                    </div>");
        }

        AppendLine(sb, "                </div>");
        AppendLine(sb, "            </section>");

        // Metric deltas
        if (comparison is not null && comparison.MetricDeltas.Count > 0)
        {
            AppendLine(sb, "            <section class=\"section\">");
            AppendLine(sb, "                <h2>Comparação Antes vs Depois (Métricas)</h2>");
            AppendLine(sb, "                <div class=\"table-wrap\">");
            AppendLine(sb, "                    <table>");
            AppendLine(
                sb,
                "                        <thead><tr><th>Métrica</th><th>Antes</th><th>Depois</th><th>Estado</th></tr></thead>"
            );
            AppendLine(sb, "                        <tbody>");
            foreach (var delta in comparison.MetricDeltas)
            {
                var badgeClass = delta.Improved ? "pill-green" : "pill-neutral";
                var badgeText = delta.Improved ? "Melhorou" : "Sem melhoria";
                AppendLine(
                    sb,
                    $"                            <tr><td>{Encode(delta.Label)}</td><td>{Encode(delta.BeforeValue)}</td><td>{Encode(delta.AfterValue)}</td><td><span class=\"pill {badgeClass}\">{badgeText}</span></td></tr>"
                );
            }

            AppendLine(sb, "                        </tbody>");
            AppendLine(sb, "                    </table>");
            AppendLine(sb, "                </div>");
            AppendLine(sb, "            </section>");
        }

        // Hardware overview
        AppendLine(sb, "            <section class=\"section\">");
        AppendLine(sb, "                <h2>Hardware &amp; Sistema</h2>");
        AppendLine(sb, "                <div class=\"hw-grid\">");
        foreach (var (label, value) in BuildHardwareRows(activeSnapshot))
        {
            AppendLine(sb, "                    <div class=\"hw-item\">");
            AppendLine(
                sb,
                $"                        <span class=\"hw-label\">{Encode(label)}</span>"
            );
            AppendLine(
                sb,
                $"                        <span class=\"hw-value\">{Encode(value)}</span>"
            );
            AppendLine(sb, "                    </div>");
        }

        AppendLine(sb, "                </div>");
        AppendLine(sb, "            </section>");

        // Findings
        AppendLine(sb, "            <section class=\"section\">");
        AppendLine(sb, "                <h2>Achados e Recomendações</h2>");
        if (activeEval.Findings.Count == 0)
        {
            AppendLine(sb, $"                <div class=\"empty-ok\">{NoFindingsMessage}</div>");
        }
        else
        {
            AppendLine(sb, "                <div class=\"table-wrap\">");
            AppendLine(sb, "                    <table>");
            AppendLine(
                sb,
                "                        <thead><tr><th>Severidade</th><th>Pilar</th><th>Pts</th><th>Problema</th><th>Valor Medido</th><th>Benefício Esperado</th><th>Ação Recomendada</th></tr></thead>"
            );
            AppendLine(sb, "                        <tbody>");
            foreach (var finding in activeEval.Findings)
            {
                var sevClass = GetSeverityPillClass(finding.Severity);
                AppendLine(
                    sb,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"                            <tr><td><span class=\"pill {sevClass}\">{FormatSeverity(finding.Severity)}</span></td><td>{Encode(GetPillarDisplayName(finding.Pillar))}</td><td class=\"num\">-{finding.PointsDeducted}</td><td><strong>{Encode(finding.Title)}</strong></td><td>{Encode(finding.MeasuredValue)}</td><td>{Encode(finding.ExpectedBenefit)}</td><td>{Encode(finding.RecommendedAction)}</td></tr>"
                    )
                );
            }

            AppendLine(sb, "                        </tbody>");
            AppendLine(sb, "                    </table>");
            AppendLine(sb, "                </div>");
        }

        AppendLine(sb, "            </section>");

        // Visual apps
        var visualApps = activeSnapshot.VisualApps ?? [];
        if (visualApps.Count > 0)
        {
            AppendLine(sb, "            <section class=\"section\">");
            AppendLine(sb, "                <h2>Aplicações Visuais Protegidas</h2>");
            AppendLine(sb, "                <div class=\"table-wrap\">");
            AppendLine(sb, "                    <table>");
            AppendLine(
                sb,
                "                        <thead><tr><th>Aplicação</th><th>Processo</th><th>Estado</th><th>Impacto</th></tr></thead>"
            );
            AppendLine(sb, "                        <tbody>");
            foreach (var app in visualApps)
            {
                AppendLine(
                    sb,
                    $"                            <tr><td><strong>{Encode(app.AppName)}</strong></td><td><code>{Encode(app.ProcessName)}</code></td><td>{Encode(FormatVisualAppStatus(app))}</td><td>{Encode(app.ImpactSummary)}</td></tr>"
                );
            }

            AppendLine(sb, "                        </tbody>");
            AppendLine(sb, "                    </table>");
            AppendLine(sb, "                </div>");
            AppendLine(sb, "            </section>");
        }

        // CPU Hogs
        var cpuHogs = activeSnapshot.ActiveCpuHogs ?? [];
        if (cpuHogs.Count > 0)
        {
            AppendLine(sb, "            <section class=\"section\">");
            AppendLine(sb, "                <h2>Radar de CPU (Serviços e Tarefas)</h2>");
            AppendLine(sb, "                <div class=\"table-wrap\">");
            AppendLine(sb, "                    <table>");
            AppendLine(
                sb,
                "                        <thead><tr><th>Item</th><th>Tipo</th><th>Categoria</th><th>Alvo</th><th>Estado</th><th>Motivo</th></tr></thead>"
            );
            AppendLine(sb, "                        <tbody>");
            foreach (var hog in cpuHogs)
            {
                var statusClass = hog.IsActive ? "pill-yellow" : "pill-green";
                var statusText = hog.IsActive ? "Ativo" : "Inativo";
                AppendLine(
                    sb,
                    $"                            <tr><td><strong>{Encode(hog.DisplayName)}</strong></td><td>{Encode(FormatCpuHogKind(hog.Kind))}</td><td>{Encode(hog.Category)}</td><td><code>{Encode(hog.TargetName)}</code></td><td><span class=\"pill {statusClass}\">{statusText}</span></td><td>{Encode(hog.Reason)}</td></tr>"
                );
            }

            AppendLine(sb, "                        </tbody>");
            AppendLine(sb, "                    </table>");
            AppendLine(sb, "                </div>");
            AppendLine(sb, "            </section>");
        }

        // Duplicate apps
        var duplicateApps = activeSnapshot.DuplicateApps ?? [];
        if (duplicateApps.Count > 0)
        {
            AppendLine(sb, "            <section class=\"section\">");
            AppendLine(sb, "                <h2>Aplicações Duplicadas ou em Conflito</h2>");
            AppendLine(sb, "                <div class=\"table-wrap\">");
            AppendLine(sb, "                    <table>");
            AppendLine(
                sb,
                "                        <thead><tr><th>Família / Grupo</th><th>Entradas Detetadas</th><th>Recomendação</th></tr></thead>"
            );
            AppendLine(sb, "                        <tbody>");
            foreach (var group in duplicateApps)
            {
                var versions = string.Join(", ", group.InstalledVersions ?? []);
                AppendLine(
                    sb,
                    $"                            <tr><td><strong>{Encode(group.FamilyName)}</strong></td><td>{Encode(versions)}</td><td>{Encode(group.Recommendation)}</td></tr>"
                );
            }

            AppendLine(sb, "                        </tbody>");
            AppendLine(sb, "                    </table>");
            AppendLine(sb, "                </div>");
            AppendLine(sb, "            </section>");
        }

        AppendLine(sb, "        </main>");

        // Footer with revert paths
        AppendLine(sb, "        <footer class=\"report-footer\">");
        AppendLine(sb, "            <h3>Reversibilidade &amp; Caminhos de Backup</h3>");
        AppendLine(sb, "            <ul class=\"backup-list\">");
        AppendLine(
            sb,
            $"                <li><strong>Reversão de Otimizações:</strong> <code>{Encode(Shared.RevertDirectory)}</code></li>"
        );
        AppendLine(
            sb,
            $"                <li><strong>Sessão de Diagnóstico:</strong> <code>{Encode(DiagnosticSessionStore.DefaultSessionPath)}</code></li>"
        );
        AppendLine(
            sb,
            $"                <li><strong>Reversão do Radar de CPU:</strong> <code>{Encode(CpuHogRadarService.DefaultUndoStorePath)}</code></li>"
        );
        AppendLine(sb, "            </ul>");
        AppendLine(
            sb,
            "            <p class=\"legal-note\">SUD Optimizer (GNU GPL v3.0) — Relatório 100% Offline</p>"
        );
        AppendLine(sb, "        </footer>");

        AppendLine(sb, "    </div>");
        AppendLine(sb, "</body>");
        AppendLine(sb, "</html>");

        return sb.ToString();
    }

    /// <summary>
    ///     Writes both HTML and Markdown reports as UTF-8 (no BOM) files into
    ///     <paramref name="outputDirectory"/> using atomic temp-file replacement.
    /// </summary>
    public async Task<(string HtmlPath, string MarkdownPath)> ExportToFilesAsync(
        DiagnosticSession session,
        string outputDirectory,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var activeSnapshot = session.After ?? session.Before;
        var safeMachine = SanitizeFileNameSegment(activeSnapshot.MachineName);
        var timestamp = activeSnapshot.CapturedAtUtc.ToString(
            "yyyyMMdd-HHmmss",
            CultureInfo.InvariantCulture
        );
        var stem = $"SUD-Optimizer-Relatorio-{safeMachine}-{timestamp}";

        var fullOutputDir = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullOutputDir);

        var htmlPath = Path.Combine(fullOutputDir, stem + ".html");
        var markdownPath = Path.Combine(fullOutputDir, stem + ".md");

        var htmlContent = BuildHtml(session);
        var markdownContent = BuildMarkdown(session);

        await WriteUtf8AtomicallyAsync(htmlPath, htmlContent, cancellationToken);
        await WriteUtf8AtomicallyAsync(markdownPath, markdownContent, cancellationToken);

        return (htmlPath, markdownPath);
    }

    private static async Task WriteUtf8AtomicallyAsync(
        string targetPath,
        string content,
        CancellationToken cancellationToken
    )
    {
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, content, _utf8NoBom, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private static string? LoadEmbeddedLogoDataUri()
    {
        var assembly = typeof(DiagnosticReportExporter).Assembly;
        var resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(n =>
                n.EndsWith("sud-logo-report.png", StringComparison.OrdinalIgnoreCase)
            );
        if (resourceName is null)
            return null;

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            return null;

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        if (memory.Length == 0)
            return null;

        return "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
    }

    private static List<(string Label, string Value)> BuildHardwareRows(DiagnosticSnapshot snapshot)
    {
        var rows = new List<(string Label, string Value)>(14)
        {
            ("Sistema Operativo", Fallback(snapshot.OsDisplay)),
            (
                "CPU",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{Fallback(snapshot.CpuName)} ({snapshot.CpuCoreCount} núcleos)"
                )
            ),
            ("RAM Total", string.Create(CultureInfo.InvariantCulture, $"{snapshot.RamTotalGb:0.0} GB")),
        };

        if (!string.IsNullOrWhiteSpace(snapshot.MotherboardName))
            rows.Add(("Motherboard", snapshot.MotherboardName));

        rows.Add(("GPU Principal", Fallback(snapshot.PrimaryGpuName)));

        if (snapshot.HasNvidiaGpu)
        {
            var nvidiaParts = new List<string>(4)
            {
                $"ReBAR: {FormatReBarStatus(snapshot.NvidiaReBarStatus)}",
            };
            if (snapshot.NvidiaBar1MiB.HasValue)
            {
                nvidiaParts.Add(
                    string.Create(CultureInfo.InvariantCulture, $"BAR1: {snapshot.NvidiaBar1MiB.Value} MiB")
                );
            }

            if (!string.IsNullOrWhiteSpace(snapshot.NvidiaPState))
                nvidiaParts.Add($"P-State: {snapshot.NvidiaPState.Trim()}");

            if (snapshot.NvidiaTempC.HasValue)
            {
                nvidiaParts.Add(
                    string.Create(CultureInfo.InvariantCulture, $"Temp: {snapshot.NvidiaTempC.Value:0.0} °C")
                );
            }

            if (snapshot.HagsEnabled.HasValue)
                nvidiaParts.Add(snapshot.HagsEnabled.Value ? "HAGS: Ativo" : "HAGS: Desativado");

            rows.Add(("Telemetria NVIDIA", string.Join(" · ", nvidiaParts)));
        }

        var networkParts = new List<string>(4)
        {
            $"NAT: {FormatNatTopology(snapshot.NatTopology)}",
        };
        if (snapshot.CurrentDnsAvgMs.HasValue)
        {
            networkParts.Add(
                string.Create(CultureInfo.InvariantCulture, $"DNS: {snapshot.CurrentDnsAvgMs.Value:0.0} ms")
            );
        }

        if (snapshot.HasWifiAdapter)
        {
            networkParts.Add(snapshot.IsLikelyUsbWifi ? "Wi-Fi: USB" : "Wi-Fi: Integrado/PCIe");
            if (snapshot.WifiPowerSavingMode.HasValue)
            {
                networkParts.Add(
                    $"Energia Wi-Fi: {FormatWifiPowerSavingMode(snapshot.WifiPowerSavingMode.Value)}"
                );
            }

            if (snapshot.UsbSelectiveSuspendEnabled.HasValue && snapshot.IsLikelyUsbWifi)
            {
                networkParts.Add(
                    snapshot.UsbSelectiveSuspendEnabled.Value
                        ? "Suspensão USB: Ativa"
                        : "Suspensão USB: Desativada"
                );
            }
        }
        else
        {
            networkParts.Add("Wi-Fi: Não detetado");
        }

        rows.Add(("Rede & DNS", string.Join(" · ", networkParts)));

        var formFactor = snapshot.IsDesktop ? "Desktop" : "Portátil";
        var powerPlan = string.IsNullOrWhiteSpace(snapshot.ActivePowerPlanName)
            ? "Não disponível"
            : snapshot.ActivePowerPlanName;
        rows.Add(("Plano de Energia", $"{powerPlan} ({formFactor})"));

        rows.Add(
            (
                "Tempo Ligado (Uptime)",
                string.Create(CultureInfo.InvariantCulture, $"{snapshot.UptimeDays:0.0} dias")
            )
        );

        var sysFree = snapshot.SystemDriveFreePercent.HasValue
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{snapshot.SystemDriveFreePercent.Value:0.0}%"
            )
            : "—";
        rows.Add(("Espaço Livre (Sistema)", sysFree));

        rows.Add(
            (
                "Cache de Shaders",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{snapshot.ShaderCacheTotalBytes / OneMibBytes:0.0} MB"
                )
            )
        );

        if (snapshot.AutomaticManagedPagefile.HasValue)
        {
            rows.Add(
                (
                    "Pagefile",
                    snapshot.AutomaticManagedPagefile.Value ? "Automático (Windows)" : "Manual / fixo"
                )
            );
        }

        rows.Add(("VBS / HVCI", snapshot.IsVbsEnabled ? "Ativo" : "Desativado"));

        return rows;
    }

    private static void AppendScoreCard(
        StringBuilder sb,
        string label,
        HealthEvaluation evaluation
    )
    {
        var lightClass = GetTrafficLightPillClass(evaluation.TrafficLight);
        AppendLine(sb, "                    <div class=\"score-card\">");
        AppendLine(sb, $"                        <span class=\"card-label\">{Encode(label)}</span>");
        AppendLine(
            sb,
            string.Create(
                CultureInfo.InvariantCulture,
                $"                        <div class=\"score-number\">{evaluation.TotalScore}<span>/100</span></div>"
            )
        );
        AppendLine(
            sb,
            $"                        <span class=\"pill {lightClass}\">{FormatTrafficLight(evaluation.TrafficLight)}</span>"
        );
        AppendLine(sb, "                    </div>");
    }

    private static void AppendMetaChip(StringBuilder sb, string label, string value)
    {
        AppendLine(
            sb,
            $"                <div class=\"meta-chip\"><span class=\"meta-label\">{Encode(label)}</span><span class=\"meta-value\">{Encode(value)}</span></div>"
        );
    }

    private static string SanitizeFileNameSegment(string? machineName)
    {
        if (string.IsNullOrWhiteSpace(machineName))
            return "PC";

        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var sb = new StringBuilder(Math.Min(machineName.Length, MaxMachineFileNameLength));
        foreach (var ch in machineName.Trim())
        {
            if (invalid.Contains(ch) || char.IsControl(ch))
                continue;

            var normalized = char.IsWhiteSpace(ch) ? '-' : ch;
            sb.Append(normalized);
            if (sb.Length >= MaxMachineFileNameLength)
                break;
        }

        var result = sb.ToString().Trim(' ', '.', '-');
        return string.IsNullOrEmpty(result) ? "PC" : result;
    }

    private static double CalculatePercentage(int score, int maxScore)
    {
        if (maxScore <= 0)
            return 0.0;

        return Math.Clamp(score * 100.0 / maxScore, 0.0, 100.0);
    }

    private static string FormatSignedDelta(int delta) =>
        delta > 0
            ? string.Create(CultureInfo.InvariantCulture, $"+{delta}")
            : delta.ToString(CultureInfo.InvariantCulture);

    private static string FormatTimestampPair(DateTimeOffset utc)
    {
        var utcText = utc.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
        var localText = utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $"{utcText} (local: {localText})";
    }

    private static string FormatTrafficLight(HealthTrafficLight trafficLight) =>
        trafficLight switch
        {
            HealthTrafficLight.Green => "Verde",
            HealthTrafficLight.Yellow => "Amarelo",
            HealthTrafficLight.Red => "Vermelho",
            _ => trafficLight.ToString(),
        };

    private static string FormatSeverity(FindingSeverity severity) =>
        severity switch
        {
            FindingSeverity.Critical => "Crítico",
            FindingSeverity.Warning => "Aviso",
            FindingSeverity.Info => "Info",
            _ => severity.ToString(),
        };

    private static string GetPillarDisplayName(HealthPillar pillar) =>
        pillar switch
        {
            HealthPillar.Gpu => "GPU & Gráficos",
            HealthPillar.Network => "Rede & DNS",
            HealthPillar.SystemPower => "Sistema & Energia",
            HealthPillar.Storage => "Armazenamento & Limpeza",
            HealthPillar.ProcessesPrivacy => "Processos & Privacidade",
            _ => pillar.ToString(),
        };

    private static string FormatReBarStatus(ResizableBarStatus status) =>
        status switch
        {
            ResizableBarStatus.Active => "Ativo",
            ResizableBarStatus.Inactive => "Inativo",
            _ => "Desconhecido",
        };

    private static string FormatNatTopology(NatTopology topology) =>
        topology switch
        {
            NatTopology.DirectPublic => "Direto (Público)",
            NatTopology.DoubleNat => "Duplo NAT",
            NatTopology.CarrierGradeNat => "CGNAT",
            NatTopology.DoubleNatAndCgnat => "Duplo NAT + CGNAT",
            _ => "Sem ligação",
        };

    private static string FormatWifiPowerSavingMode(WifiPowerSavingMode mode) =>
        mode switch
        {
            WifiPowerSavingMode.MaximumPerformance => "Desempenho máximo",
            WifiPowerSavingMode.LowPowerSaving => "Poupança baixa",
            WifiPowerSavingMode.MediumPowerSaving => "Poupança média",
            WifiPowerSavingMode.MaximumPowerSaving => "Poupança máxima",
            _ => mode.ToString(),
        };

    private static string FormatVisualAppStatus(VisualAppMatch app)
    {
        if (app.IsRunning)
            return "Em execução";
        if (app.IsInstalled)
            return "Instalada";
        return "Detetada";
    }

    private static string FormatCpuHogKind(CpuHogTargetKind kind) =>
        kind switch
        {
            CpuHogTargetKind.WindowsService => "Serviço",
            CpuHogTargetKind.ScheduledTask => "Tarefa agendada",
            _ => kind.ToString(),
        };

    private static string GetTrafficLightPillClass(HealthTrafficLight trafficLight) =>
        trafficLight switch
        {
            HealthTrafficLight.Green => "pill-green",
            HealthTrafficLight.Yellow => "pill-yellow",
            HealthTrafficLight.Red => "pill-red",
            _ => "pill-neutral",
        };

    private static string GetSeverityPillClass(FindingSeverity severity) =>
        severity switch
        {
            FindingSeverity.Critical => "pill-red",
            FindingSeverity.Warning => "pill-yellow",
            FindingSeverity.Info => "pill-info",
            _ => "pill-neutral",
        };

    private static string GetBarToneClass(double percentage) =>
        percentage switch
        {
            >= 80.0 => "bar-green",
            >= 50.0 => "bar-yellow",
            _ => "bar-red",
        };

    private static string EscapeMarkdownInline(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "—";

        return value
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace("`", "'", StringComparison.Ordinal)
            .Trim();
    }

    private static string EscapeMarkdownCell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "—";

        return value
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace("|", @"\|", StringComparison.Ordinal)
            .Trim();
    }

    private static string Fallback(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string Encode(string? value) =>
        WebUtility.HtmlEncode(value ?? string.Empty);

    private static void AppendLine(StringBuilder sb) => sb.Append('\n');

    private static void AppendLine(StringBuilder sb, string line) =>
        sb.Append(line).Append('\n');

    private const string InlineCss = """
                * { box-sizing: border-box; }
                body {
                    margin: 0;
                    padding: 24px;
                    font-family: 'Segoe UI', system-ui, -apple-system, sans-serif;
                    font-size: 14px;
                    line-height: 1.5;
                    color: #0F172A;
                    background: #F1F5F9;
                }
                .report-shell {
                    max-width: 1080px;
                    margin: 0 auto;
                    background: #FFFFFF;
                    border: 1px solid #CBD5E1;
                    border-radius: 14px;
                    overflow: hidden;
                    box-shadow: 0 12px 32px rgba(15, 23, 42, 0.08);
                }
                .report-header {
                    background: #0F172A;
                    color: #F8FAFC;
                    padding: 24px 28px;
                    border-bottom: 4px solid #38BDF8;
                }
                .brand-row {
                    display: flex;
                    align-items: center;
                    gap: 18px;
                }
                .brand-logo {
                    height: 48px;
                    width: auto;
                    border-radius: 8px;
                    background: rgba(255, 255, 255, 0.06);
                    padding: 4px;
                }
                .brand-badge {
                    display: inline-flex;
                    align-items: center;
                    padding: 8px 14px;
                    border-radius: 8px;
                    background: #1E293B;
                    border: 1px solid #38BDF8;
                    color: #38BDF8;
                    font-weight: 700;
                    letter-spacing: 0.02em;
                }
                .report-header h1 {
                    margin: 0;
                    font-size: 22px;
                    font-weight: 700;
                    letter-spacing: -0.01em;
                }
                .subtitle {
                    margin: 4px 0 0;
                    color: #94A3B8;
                    font-size: 13px;
                }
                .meta-grid {
                    display: grid;
                    grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
                    gap: 10px;
                    margin-top: 18px;
                }
                .meta-chip {
                    background: rgba(30, 41, 59, 0.9);
                    border: 1px solid rgba(148, 163, 184, 0.25);
                    border-radius: 8px;
                    padding: 8px 12px;
                    display: flex;
                    flex-direction: column;
                    gap: 2px;
                }
                .meta-label {
                    font-size: 11px;
                    text-transform: uppercase;
                    letter-spacing: 0.06em;
                    color: #38BDF8;
                    font-weight: 600;
                }
                .meta-value {
                    font-size: 13px;
                    color: #F8FAFC;
                    word-break: break-word;
                }
                .report-body {
                    padding: 24px 28px;
                }
                .section {
                    margin-bottom: 24px;
                    break-inside: avoid;
                }
                .section:last-child { margin-bottom: 0; }
                .section h2 {
                    margin: 0 0 12px;
                    font-size: 16px;
                    font-weight: 700;
                    color: #0F172A;
                    padding-bottom: 6px;
                    border-bottom: 2px solid #E2E8F0;
                }
                .hero-grid {
                    display: grid;
                    grid-template-columns: 1fr auto 1fr;
                    gap: 16px;
                    align-items: stretch;
                }
                .hero-single {
                    display: grid;
                    grid-template-columns: minmax(220px, 280px) 1fr;
                    gap: 16px;
                    align-items: center;
                }
                .score-card, .delta-card {
                    background: #F8FAFC;
                    border: 1px solid #E2E8F0;
                    border-radius: 12px;
                    padding: 16px 20px;
                    text-align: center;
                    display: flex;
                    flex-direction: column;
                    align-items: center;
                    justify-content: center;
                    gap: 6px;
                }
                .delta-card { min-width: 150px; }
                .card-label {
                    font-size: 12px;
                    font-weight: 600;
                    text-transform: uppercase;
                    letter-spacing: 0.05em;
                    color: #475569;
                }
                .score-number {
                    font-size: 40px;
                    font-weight: 800;
                    line-height: 1.05;
                    color: #0F172A;
                }
                .score-number span {
                    font-size: 18px;
                    font-weight: 600;
                    color: #64748B;
                    margin-left: 2px;
                }
                .delta-badge {
                    font-size: 24px;
                    font-weight: 800;
                    padding: 6px 14px;
                    border-radius: 999px;
                    background: #E2E8F0;
                    color: #334155;
                }
                .delta-badge[data-trend="delta-positive"] {
                    background: #DCFCE7;
                    color: #166534;
                }
                .delta-badge[data-trend="delta-negative"] {
                    background: #FEE2E2;
                    color: #991B1B;
                }
                .muted-note {
                    font-size: 12px;
                    color: #64748B;
                }
                .baseline-note {
                    margin: 0;
                    padding: 14px 16px;
                    background: #F8FAFC;
                    border-left: 4px solid #38BDF8;
                    border-radius: 6px;
                    color: #334155;
                }
                .pill {
                    display: inline-flex;
                    align-items: center;
                    padding: 2px 10px;
                    border-radius: 999px;
                    font-size: 12px;
                    font-weight: 700;
                    white-space: nowrap;
                }
                .pill-green { background: #DCFCE7; color: #166534; border: 1px solid #16A34A; }
                .pill-yellow { background: #FEF3C7; color: #92400E; border: 1px solid #D97706; }
                .pill-red { background: #FEE2E2; color: #991B1B; border: 1px solid #DC2626; }
                .pill-info { background: #E0F2FE; color: #075985; border: 1px solid #38BDF8; }
                .pill-neutral { background: #F1F5F9; color: #475569; border: 1px solid #CBD5E1; }
                .pillar-list {
                    display: flex;
                    flex-direction: column;
                    gap: 12px;
                }
                .pillar-row {
                    background: #F8FAFC;
                    border: 1px solid #E2E8F0;
                    border-radius: 10px;
                    padding: 10px 14px;
                }
                .pillar-head {
                    display: flex;
                    justify-content: space-between;
                    align-items: baseline;
                    gap: 12px;
                    margin-bottom: 6px;
                }
                .pillar-name { font-weight: 600; color: #0F172A; }
                .pillar-score { font-size: 13px; color: #475569; font-weight: 600; }
                .pillar-track {
                    height: 10px;
                    background: #E2E8F0;
                    border-radius: 999px;
                    overflow: hidden;
                }
                .pillar-fill { height: 100%; border-radius: 999px; }
                .bar-green { background: #16A34A; }
                .bar-yellow { background: #D97706; }
                .bar-red { background: #DC2626; }
                .hw-grid {
                    display: grid;
                    grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
                    gap: 10px;
                }
                .hw-item {
                    background: #F8FAFC;
                    border: 1px solid #E2E8F0;
                    border-radius: 8px;
                    padding: 10px 12px;
                    display: flex;
                    flex-direction: column;
                    gap: 2px;
                }
                .hw-label {
                    font-size: 11px;
                    text-transform: uppercase;
                    letter-spacing: 0.04em;
                    color: #64748B;
                    font-weight: 600;
                }
                .hw-value {
                    font-size: 13px;
                    color: #0F172A;
                    font-weight: 600;
                    word-break: break-word;
                }
                .table-wrap { overflow-x: auto; }
                table {
                    width: 100%;
                    border-collapse: collapse;
                    font-size: 13px;
                }
                th, td {
                    padding: 9px 10px;
                    border-bottom: 1px solid #E2E8F0;
                    text-align: left;
                    vertical-align: top;
                    word-break: break-word;
                }
                th {
                    background: #F8FAFC;
                    font-size: 11px;
                    text-transform: uppercase;
                    letter-spacing: 0.04em;
                    color: #475569;
                    font-weight: 700;
                }
                td.num { text-align: right; font-weight: 700; white-space: nowrap; }
                code {
                    font-family: Consolas, 'Cascadia Mono', monospace;
                    font-size: 12px;
                    background: #F1F5F9;
                    border: 1px solid #E2E8F0;
                    border-radius: 4px;
                    padding: 1px 5px;
                    word-break: break-all;
                }
                .empty-ok {
                    background: #F0FDF4;
                    border: 1px solid #86EFAC;
                    color: #166534;
                    border-radius: 10px;
                    padding: 12px 16px;
                    font-weight: 600;
                }
                .report-footer {
                    background: #F8FAFC;
                    border-top: 1px solid #E2E8F0;
                    padding: 18px 28px;
                    font-size: 12px;
                    color: #475569;
                    break-inside: avoid;
                }
                .report-footer h3 {
                    margin: 0 0 8px;
                    font-size: 13px;
                    color: #0F172A;
                }
                .backup-list {
                    margin: 0;
                    padding-left: 18px;
                    display: flex;
                    flex-direction: column;
                    gap: 4px;
                }
                .legal-note {
                    margin: 12px 0 0;
                    color: #64748B;
                    font-weight: 600;
                }
                @media (max-width: 720px) {
                    body { padding: 12px; }
                    .hero-grid, .hero-single { grid-template-columns: 1fr; }
                }
                @media print {
                    @page { size: A4; margin: 12mm; }
                    body {
                        padding: 0;
                        background: #FFFFFF;
                        -webkit-print-color-adjust: exact;
                        print-color-adjust: exact;
                    }
                    .report-shell {
                        max-width: none;
                        border: none;
                        border-radius: 0;
                        box-shadow: none;
                    }
                    .report-body { padding: 16px 0; }
                    .report-header, .report-footer { border-radius: 0; }
                    tr { break-inside: avoid; }
                }
        """;
}
