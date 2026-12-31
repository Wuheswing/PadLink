import SwiftUI

@main
struct PadLinkApp: App {
    @StateObject private var coordinator = ConnectionCoordinator()

    var body: some Scene {
        WindowGroup {
            RootContainerView()
                .environmentObject(coordinator)
                .preferredColorScheme(.dark)
                .onOpenURL { url in
                    if let payload = PadLinkBinaryCodec.parsePairingURI(url.absoluteString) {
                        coordinator.connect(with: payload)
                    }
                }
        }
    }
}

struct RootContainerView: View {
    @EnvironmentObject var coordinator: ConnectionCoordinator

    var body: some View {
        Group {
            if coordinator.isConnected {
                RemoteWorkspaceView()
            } else {
                ConnectionHubView()
            }
        }
        .animation(.easeInOut(duration: 0.22), value: coordinator.isConnected)
    }
}
