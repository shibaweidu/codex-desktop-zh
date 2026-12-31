import AppKit
import SwiftUI

struct CodexImportRequest: Identifiable {
    let id = UUID()
    var expectedID: String? = nil
}

struct CodexImportView: View {
    let request: CodexImportRequest
    private let store = try? CodexImportStore()
    @Environment(\.dismiss) private var dismiss
    @State private var form = CodexImport()
    @State private var clipboardRevision: Int?
    @State private var errorText: String?
    @State private var confirming = false
    @State private var completed = false
    @State private var backup: URL?

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Text("导入 Codex").font(.title2.bold())
                Spacer()
                if !completed { Button("从剪贴板导入") { paste() } }
            }
            Divider()
            if completed {
                Label("配置已就绪。请完全退出并重新打开 Codex，再新建会话。", systemImage: "checkmark.circle.fill")
                if let backup {
                    Text("备份可能包含原有密钥，请妥善保管。").foregroundStyle(.secondary)
                    Text(backup.path).font(.callout.monospaced()).textSelection(.enabled)
                }
            } else {
                Text("从 API 密钥页复制配置，或手动填写下列内容。导入后，新请求将发送到所选服务商。")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                Form {
                    TextField("服务商名称", text: $form.name)
                    TextField("接口地址", text: $form.endpoint)
                    TextField("模型", text: $form.model)
                    SecureField("API 密钥", text: $form.apiKey)
                    Picker("传输方式", selection: $form.transport) {
                        Text("HTTP").tag(CodexImport.Transport.http)
                        Text("WebSocket").tag(CodexImport.Transport.websocket)
                    }.pickerStyle(.segmented)
                }.textFieldStyle(.roundedBorder)
                Text("密钥将以明文保存到下面的配置文件。修改前会备份原配置，保留其他服务商和原有登录信息。")
                    .font(.callout).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                if let store {
                    Text(store.target.path).font(.callout.monospaced()).textSelection(.enabled)
                } else {
                    Text(CodexImportError.file.rawValue).foregroundStyle(.orange)
                }
                if let errorText { Text(errorText).foregroundStyle(.orange) }
            }
            Divider()
            HStack {
                Spacer()
                Button(completed ? "完成" : "取消") { dismiss() }.keyboardShortcut(.cancelAction)
                if !completed {
                    Button("检查并导入") {
                        do {
                            form = try form.validated()
                            errorText = nil
                            confirming = true
                        } catch { errorText = (error as? CodexImportError)?.rawValue ?? CodexImportError.fields.rawValue }
                    }.buttonStyle(.borderedProminent).disabled(store == nil || form.apiKey.isEmpty)
                }
            }
        }
        .padding(26).frame(width: 536)
        .preferredColorScheme(.dark)
        .onAppear { if let id = request.expectedID { paste(matching: id) } }
        .alert("确认切换 Codex 服务商？", isPresented: $confirming) {
            Button("取消", role: .cancel) {}
            Button("写入配置", role: .destructive) { save() }
        } message: {
            Text("新会话的请求和 API 密钥会发往以下地址，请确认你信任它。\n\n\(form.endpoint)\n\(form.model)  ·  \(form.transport == .websocket ? "WebSocket" : "HTTP")\n\n密钥将以明文写入 \(store?.target.path ?? "")。备份也可能含有密钥。")
        }
    }

    private func paste(matching id: String? = nil) {
        let board = NSPasteboard.general
        let revision = board.changeCount
        do {
            form = try CodexImport.fromClipboard(board.string(forType: .string), matching: id)
            clipboardRevision = revision
            errorText = nil
        } catch {
            form.apiKey = ""
            clipboardRevision = nil
            errorText = (error as? CodexImportError)?.rawValue ?? CodexImportError.clipboard.rawValue
        }
    }

    private func save() {
        guard let store else { return }
        do {
            backup = try store.save(form)
            form.apiKey = ""
            completed = true
            if let revision = clipboardRevision, NSPasteboard.general.changeCount == revision {
                NSPasteboard.general.clearContents()
            }
        } catch {
            errorText = (error as? CodexImportError)?.rawValue ?? CodexImportError.file.rawValue
        }
    }
}
