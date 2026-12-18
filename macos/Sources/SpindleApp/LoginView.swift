import SpindleCore
import SwiftUI

struct LoginView: View {
    @Environment(AppModel.self) private var app
    @State private var serverUrl: String = ""
    @State private var username: String = ""
    @State private var password: String = ""
    @State private var isLoading: Bool = false
    @State private var errorMessage: String?

    var body: some View {
        ZStack {
            MeshGradient(
                width: 3,
                height: 3,
                points: [
                    SIMD2(0, 0), SIMD2(0.5, 0), SIMD2(1, 0),
                    SIMD2(0, 0.5), SIMD2(0.55, 0.45), SIMD2(1, 0.5),
                    SIMD2(0, 1), SIMD2(0.5, 1), SIMD2(1, 1),
                ],
                colors: [
                    Color.accentColor.opacity(0.28), Color.purple.opacity(0.18), Color.blue.opacity(0.16),
                    Color.pink.opacity(0.14), Color(nsColor: .windowBackgroundColor), Color.indigo.opacity(0.20),
                    Color(nsColor: .windowBackgroundColor), Color.accentColor.opacity(0.12), Color(nsColor: .windowBackgroundColor),
                ]
            )
            .ignoresSafeArea()

            VStack(spacing: 26) {
                VStack(spacing: 10) {
                    Image(systemName: "opticaldisc.fill")
                        .font(.system(size: 36, weight: .medium))
                        .foregroundStyle(.white)
                        .frame(width: 74, height: 74)
                        .background(
                            LinearGradient(
                                colors: [Color.accentColor, Color.purple],
                                startPoint: .topLeading,
                                endPoint: .bottomTrailing
                            ),
                            in: RoundedRectangle(cornerRadius: 20, style: .continuous)
                        )
                        .glassEffect(.regular, in: .rect(cornerRadius: 20))

                    Text("留声 Spindle")
                        .font(.system(size: 28, weight: .bold, design: .rounded))

                    Text("连接你的 Emby 音乐库")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }

                VStack(alignment: .leading, spacing: 14) {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("服务器地址")
                            .font(.caption.weight(.medium))
                            .foregroundStyle(.secondary)
                        TextField("例如 https://emby.example.com:8920", text: $serverUrl)
                            .textFieldStyle(.plain)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(.quaternary.opacity(0.45), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                    }

                    VStack(alignment: .leading, spacing: 6) {
                        Text("用户名")
                            .font(.caption.weight(.medium))
                            .foregroundStyle(.secondary)
                        TextField("Emby 用户名", text: $username)
                            .textFieldStyle(.plain)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(.quaternary.opacity(0.45), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                    }

                    VStack(alignment: .leading, spacing: 6) {
                        Text("密码")
                            .font(.caption.weight(.medium))
                            .foregroundStyle(.secondary)
                        SecureField("可留空", text: $password)
                            .textFieldStyle(.plain)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 9)
                            .background(.quaternary.opacity(0.45), in: RoundedRectangle(cornerRadius: 10, style: .continuous))
                            .onSubmit(submit)
                    }

                    if let errorMessage {
                        Label(errorMessage, systemImage: "exclamationmark.triangle.fill")
                            .font(.caption)
                            .foregroundStyle(.red)
                    }

                    Button(action: submit) {
                        HStack(spacing: 8) {
                            if isLoading {
                                ProgressView().controlSize(.small)
                            }
                            Text(isLoading ? "正在连接并同步…" : "登录 Emby")
                                .fontWeight(.semibold)
                        }
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 4)
                    }
                    .buttonStyle(.glassProminent)
                    .controlSize(.large)
                    .disabled(isLoading || serverUrl.trimmingCharacters(in: .whitespaces).isEmpty || username.trimmingCharacters(in: .whitespaces).isEmpty)
                    .padding(.top, 6)
                }
                .padding(26)
                .frame(width: 400)
                .glassEffect(.regular, in: .rect(cornerRadius: 24))
            }
            .padding(40)
        }
    }

    private func submit() {
        guard !isLoading else { return }
        errorMessage = nil
        isLoading = true
        Task {
            do {
                try await app.login(serverUrl: serverUrl, username: username, password: password)
            } catch {
                errorMessage = error.localizedDescription
            }
            isLoading = false
        }
    }
}
