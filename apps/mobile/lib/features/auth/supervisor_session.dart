import '../../l10n/app_localizations.dart';

enum MusterDivision {
  upper,
  valley;

  String label(AppLocalizations strings) => switch (this) {
    upper => strings.upperDivision,
    valley => strings.valleyDivision,
  };
}

class SupervisorSession {
  const SupervisorSession({required this.supervisorId, required this.division});

  final String supervisorId;
  final MusterDivision division;
}
