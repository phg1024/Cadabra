import SwiftUI

/// The word memory's report: what it would have changed on the user's own recordings, and one button to use it.
/// Short on purpose: the numbers, the recordings it made worse (few), the rest folded away.
struct WordMemoryReportView: View {
    @ObservedObject var memory: WordMemory = .shared
    @Environment(\.dismissWindow) private var dismissWindow

    var body: some View {
        Group {
            if let report = memory.report {
                ScrollView { content(report).padding(20) }
            } else {
                Text(memory.studying ? t("正在检查你的录音…", "Checking your recordings…")
                                     : t("还没有报告。", "No report yet."))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(minWidth: 520, minHeight: 420)
    }

    @ViewBuilder
    private func content(_ report: WordMemoryReport) -> some View {
        VStack(alignment: .leading, spacing: 16) {
            VStack(alignment: .leading, spacing: 4) {
                Text(t("按读音记词", "Word memory")).font(.title2.weight(.semibold))
                Text(Self.summary(report)).font(.system(size: 12)).foregroundStyle(.secondary)
            }
            HStack(spacing: 12) {
                stat(t("错字", "Characters wrong"), String(format: "%.2f%% → %.2f%%", report.before, report.after))
                stat(t("这些词说对", "These words right"), "\(report.rightBefore) → \(report.rightAfter) / \(report.said)")
                stat(t("变好 / 变差", "Better / worse"), "\(report.better) / \(report.worse)")
            }
            if !report.words.isEmpty {
                Text(Self.remembered(report)).font(.system(size: 12))
            }
            if !report.leftOut.isEmpty {
                Text(Self.leftOut(report)).font(.system(size: 11)).foregroundStyle(.secondary)
            }
            let worse = report.changes.filter { $0.verdict == "worse" }
            if !worse.isEmpty {
                VStack(alignment: .leading, spacing: 8) {
                    Text(t("变差的 \(worse.count) 句（常常是当时识别错了、你没改，它反而改对了）",
                           "The \(worse.count) made worse (often the recording's own text was a mishearing nobody fixed)"))
                        .font(.system(size: 12, weight: .semibold))
                    ForEach(worse) { ChangeRow(change: $0) }
                }
            }
            let better = report.changes.filter { $0.verdict == "better" }
            if !better.isEmpty {
                DisclosureGroup(t("改好的 \(better.count) 句", "The \(better.count) made better")) {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(better.prefix(40)) { ChangeRow(change: $0) }
                    }
                    .padding(.top, 6)
                }
                .font(.system(size: 12))
            }
            Divider()
            actions(report)
        }
    }

    @ViewBuilder
    private func actions(_ report: WordMemoryReport) -> some View {
        let inUse = Set(memory.inUse.map(\.word))
        let same = Set(report.words.map(\.word)) == inUse && !inUse.isEmpty
        HStack {
            if same {
                Label(t("正在使用", "In use"), systemImage: "checkmark.circle.fill").foregroundStyle(.green)
            } else if !report.worthAsking(inUse: []) {
                Text(t("这次没有找到明显有用的词：你的常用词和学到的改正已经认对了大部分。",
                       "Nothing clearly worth remembering this time: your vocabulary and learned fixes already get most of these right."))
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if memory.state.pending {
                Button(t("暂不", "Not now")) {
                    memory.dismiss()
                    dismissWindow(id: "word-memory")
                }
            }
            if !same && report.worthAsking(inUse: inUse) {
                Button(t("启用", "Use it")) {
                    memory.accept()
                    dismissWindow(id: "word-memory")
                }
                .keyboardShortcut(.defaultAction)
            }
        }
        .font(.system(size: 12))
    }

    private func stat(_ title: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(title).font(.system(size: 11)).foregroundStyle(.secondary)
            Text(value).font(.system(size: 15, weight: .semibold)).monospacedDigit()
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Color.primary.opacity(0.05)))
    }

    static func summary(_ report: WordMemoryReport) -> String {
        let date = report.date.map { $0.formatted(date: .abbreviated, time: .shortened) } ?? ""
        return t("\(date) 用你存下的 \(report.recordings) 段录音试过：每段都只拿其他录音里你说这些词的样子去认，和你现在的常用词、学到的改正一起用，只算多改对的。",
                 "\(date), tried on \(report.recordings) of your saved recordings, each read knowing only how you said these words in the others, on top of your vocabulary and learned fixes; only what it adds counts.")
    }

    /// The words that fixed something, most first; the others only counted.
    static func remembered(_ report: WordMemoryReport) -> String {
        let helped = report.words.filter { $0.better > 0 }.sorted { $0.better > $1.better }
        let rest = report.words.count - helped.count
        var text = t("改对了：", "Fixed: ") + helped.map { "\($0.word) ×\($0.better)" }.joined(separator: t("、", ", "))
        if helped.isEmpty { text = "" }
        if rest > 0 {
            text += (text.isEmpty ? "" : t("。", ". "))
                + t("另外 \(rest) 个词也会记住，这些录音里还没用上。", "\(rest) more words are remembered, not needed in these recordings yet.")
        }
        return text
    }

    static func leftOut(_ report: WordMemoryReport) -> String {
        func words(_ why: String) -> [String] { report.leftOut.filter { $0.last == why }.compactMap(\.first) }
        var parts: [String] = []
        let right = words("right"), unused = words("unused"), worse = words("worse")
        if !right.isEmpty { parts.append(t("\(right.count) 个本来就常写对", "\(right.count) already written right")) }
        if !unused.isEmpty { parts.append(t("\(unused.count) 个在这些录音里没起作用", "\(unused.count) changed nothing in these recordings")) }
        if !worse.isEmpty { parts.append(t("\(worse.joined(separator: "、")) 弊大于利", "\(worse.joined(separator: ", ")) did more harm than good")) }
        return t("没记的：", "Left out: ") + parts.joined(separator: t("；", "; "))
    }
}

private struct ChangeRow: View {
    var change: WordMemoryReport.Change

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            line(t("原来", "Before"), change.before)
            line(t("记词", "With it"), change.after)
            line(t("你的", "Yours"), change.reference)
        }
        .font(.system(size: 12))
        .padding(8)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 6, style: .continuous).fill(Color.primary.opacity(0.04)))
    }

    private func line(_ label: String, _ text: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(label).foregroundStyle(.secondary).fixedSize().frame(width: 52, alignment: .leading)
            Text(text).textSelection(.enabled)
        }
    }
}

/// Settings › Vocabulary: the words remembered by sound, the latest report, and checking now.
struct WordMemorySection: View {
    @ObservedObject var memory = WordMemory.shared
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        Section {
            if memory.inUse.isEmpty {
                Text(t("还没有在用。", "Not in use yet.")).foregroundStyle(.secondary)
            } else {
                Text(memory.inUse.map(\.word).joined(separator: "、")).font(.system(size: 12))
            }
            HStack {
                if memory.studying {
                    ProgressView().controlSize(.small)
                    Text(t("正在检查你的录音…", "Checking your recordings…")).foregroundStyle(.secondary)
                } else if let date = memory.state.lastStudy {
                    Text(t("上次检查：", "Last checked: ") + date.formatted(date: .abbreviated, time: .omitted)).foregroundStyle(.secondary)
                }
                Spacer()
                if memory.report != nil {
                    Button(t("查看报告", "Show Report")) { openWindow(id: "word-memory") }
                }
                Button(t("现在检查", "Check Now")) { memory.study() }.disabled(memory.studying)
                if !memory.inUse.isEmpty {
                    Button(t("不用了", "Turn Off")) { memory.forgetAll() }
                }
            }
            .font(.system(size: 12))
            if let error = memory.lastError {
                Text(error).font(.system(size: 11)).foregroundStyle(.orange)
            }
        } header: {
            Text(t("按读音记词（\(memory.inUse.count)）", "Word memory (\(memory.inUse.count))"))
        } footer: {
            Text(t("你改正过的词，记住你说它时的声音，下次听到相近的读音就写成这个词。大约每周拿你存下的训练录音检查一次，有更好的结果时请你看一眼报告、点一下启用才生效。需要打开「保存训练数据」。",
                   "Words you corrected, remembered by how you say them: when a recording sounds like one, it's written as that word. About once a week Cadabra checks this on your saved training recordings; when it finds something better, it shows a report and waits for you to turn it on. Needs Save Training Data."))
                .font(.system(size: 11)).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
        }
    }
}

/// The menu's note that a report waits.
struct WordMemoryBanner: View {
    @ObservedObject var memory = WordMemory.shared
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        if memory.state.pending, let report = memory.report {
            HStack(spacing: 8) {
                Image(systemName: "waveform.badge.magnifyingglass").foregroundStyle(.tint)
                Text(t("按读音记词：能多改对 \(report.better) 句", "Word memory: \(report.better) recordings better"))
                    .font(.system(size: 12))
                Spacer()
                Button(t("查看", "View")) {
                    openWindow(id: "word-memory")
                    NSApp.activate(ignoringOtherApps: true)
                }
                .buttonStyle(.link).font(.system(size: 12))
            }
            .padding(.horizontal, 10).padding(.vertical, 7)
            .background(RoundedRectangle(cornerRadius: 9, style: .continuous).fill(Color.primary.opacity(0.06)))
        }
    }
}
