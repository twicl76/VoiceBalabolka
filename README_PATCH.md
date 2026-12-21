# VoiceBalabolka Patch v4

- Services/RulesEngine.cs: Switched RulesEngine.Rules, FromList, ImportJson, and constructor to VoiceBalabolka.Models.PronunciationRule, added ExportJson(string filePath) overload, and made Apply() compatible with PronunciationRule property names via reflection fallback.
