# LumINE Classic

Windows 10 Mobile 向けに [sur-f0x/LumINE](https://github.com/sur-f0x/LumINE) をベースとして改変した非公式 LINE クライアント（`1.3.0.3`）です。

![icon](LumINE/Assets/StoreLogo.scale-200.png)

このプロジェクトは LINE ヤフー株式会社とは一切関係ありません。  
**非公式クライアントのため、不具合・アカウント BAN 等このアプリを使用した結果生じたいかなる損害についても一切責任を負いかねます。**

## スクリーンショット（Lumia 950 実機）
| ログイン（iPad サブ端末選択） | 友だち一覧（100 人超） | トーク画面（クラシック UI） |
| :---: | :---: | :---: |
| <img src="docs/screenshots/login.jpg" alt="ログイン画面" width="240" /> | <img src="docs/screenshots/friends.jpg" alt="友だち一覧" width="240" /> | <img src="docs/screenshots/chat.jpg" alt="トーク画面" width="240" /> |

## 元のプロジェクトからの主な変更点（1.3.0.3）
- **1対1 Planet 音声通話（新機能・Lumia 950 実機で通話確認済み）**: [vyline-dev/vyline](https://github.com/vyline-dev/vyline)（MIT）の Planet 音声通話プロトコル（`acquireCallRoute` / 純 C# NIST P-256 ECDH / Stage-1・Stage-2 KDF / SRTP `AES_CM_128_HMAC_SHA1_80` / EAS2 / Cassini protobuf / UDP `DatagramSocket`）を UWP へ移植し、`Concentus 1.1.7`（純 C# Opus）＋ UWP `AudioGraph` で端末単体での音声通話を実装
  - 1対1 トーク右上の受話器アイコンから発信可能（マイク権限を使用）
  - Windows 10 Mobile 1709 の `AudioRenderCategory.Communications` → `DeviceNotAvailable` を回避するため、`Media` / `Raw` / `Communications` / `Other` / デバイス列挙の順で自動フォールバックし、通話中は SRTP 送受信カウンタを表示
  - 既知の制限: 着信応答は現状 `acquireCallRoute` 経由のため、`NOTIFIED_RECEIVED_CALL` のルート受け渡し対応は今後の改善予定です
- **別アプリとして共存可能**: パッケージ ID（`9f2c6a10-4b7d-4e92-a315-8d61c7e4f2b9`）・プロトコル（`lumine-classic`）を分離し、本家 `LumINE` や公式版 LINE と並べてインストール可能
- **クラシック UI**: Windows 10 Mobile の旧 LINE 5.5.5 を意識したデザインへ調整
- **友だち一覧（100 人超）が表示されない不具合の修正**: `getContactsV2` のバッチサイズを `200` → `50` に縮小し、失敗時は `getContacts`（`25` 件単位）へフォールバック。名前・アイコン欠落時のフォールバック表示にも対応
- **ログイン端末タイプの選択**: `iPad (IOSIPAD)` / `Windows PC (DESKTOPWIN)` を選択可能
- **ライブタイル強化**: Windows 10 Mobile の 5 KB 制限内に収まるコンパクトなカード XML（`4950` byte ガード付き）＋ 3.5 秒間隔のローテーション表示に対応

## テスト済みの端末
- Microsoft Lumia 950 (Snapdragon 808 / 3GB RAM / Windows 10 Mobile 1709)

## インストール
※ Windows 10 Mobile 1703/1709 が必要です。
1. [Releases](../../releases) から `LumINE.Classic.appx` をダウンロード
2. 開発者モードを有効にする
3. `WinAppDeployCmd.exe` または Device Portal 等からインストール

※ 配布の `.appx` はローカル生成の自己署名証明書で署名されています。端末環境によっては自身の証明書で再署名してインストールしてください。

## ビルドについて
### ビルド環境
- Visual Studio 2017/2019/2022（UWP 開発ワークロード）または Build Tools
- Windows 10 SDK（`10.0.17763.0`）
- 対象: Windows 10 Mobile 1703（MinVersion `10.0.15063.0`）

詳細は [docs/BUILDING.md](docs/BUILDING.md) を参照してください。

## クレジット・ライセンス
本リポジトリは [sur-f0x/LumINE](https://github.com/sur-f0x/LumINE) の派生プロジェクトです。  
元プロジェクトの作者 **sur-f0x** 氏、および以下の参照元開発者に感謝いたします。

なお、元リポジトリ（`sur-f0x/LumINE`）にはルート `LICENSE` ファイルが置かれていないため、独自部分の権利は各作者に帰属します。同梱の [ACKNOWLEDGEMENTS.md](ACKNOWLEDGEMENTS.md)・[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)・[licenses/](licenses/) の各ライセンスと著作権表示を保持しています。

- [sur-f0x/LumINE](https://github.com/sur-f0x/LumINE)（ベースプロジェクト）
- [LINE-Chrome-Android-App](https://github.com/taka-4602/LINE-Chrome-Android-App): BSD-3-Clause（[原文](licenses/LINE-Chrome-Android-App-BSD-3-Clause.txt)）
- [Vyline](https://github.com/nezumi0627/vyline) / [vyline-dev/vyline](https://github.com/vyline-dev/vyline): MIT、Copyright (c) 2026 Vyline Team & nezumi0627（[原文](licenses/Vyline-MIT.txt)）
- [Concentus](https://github.com/lostromb/concentus) 1.1.7: BSD-3-Clause (Opus License)（純 C# Opus 音声コーデック）
- [linejs](https://github.com/evex-dev/linejs): MIT（[原文](licenses/linejs-MIT.txt)）
- [XamlAnimatedPng](https://github.com/xupefei/XamlAnimatedPng): Apache-2.0（[原文](LumINE/ThirdParty/XamlAnimatedPng/LICENSE.txt)）
