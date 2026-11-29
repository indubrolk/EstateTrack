import 'package:flutter/foundation.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:sqflite_common_ffi/sqflite_ffi.dart';

// Localization
import 'core/localization/locale_controller.dart';
import 'l10n/app_localizations.dart';

// Screens
import 'features/auth/presentation/login_screen.dart';
import 'features/auth/supervisor_session.dart';
import 'features/home/presentation/home_screen.dart';

// import 'features/attendance/presentation/attendance_screen.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();

  if (!kIsWeb &&
      (defaultTargetPlatform == TargetPlatform.windows ||
          defaultTargetPlatform == TargetPlatform.linux)) {
    sqfliteFfiInit();
    databaseFactory = databaseFactoryFfi;
  }

  runApp(const ProviderScope(child: EstateTrackApp()));
}

class EstateTrackApp extends StatefulWidget {
  const EstateTrackApp({super.key});

  @override
  State<EstateTrackApp> createState() => _EstateTrackAppState();
}

class _EstateTrackAppState extends State<EstateTrackApp> {
  SupervisorSession? _session;

  @override
  Widget build(BuildContext context) {
    return ValueListenableBuilder<Locale>(
      valueListenable: appLocale,
      builder: (context, selectedLocale, child) {
        return MaterialApp(
          onGenerateTitle: (context) => AppLocalizations.of(context)!.appName,
          debugShowCheckedModeBanner: false,

          // Current selected language
          locale: selectedLocale,

          // Supported languages
          supportedLocales: AppLocalizations.supportedLocales,

          // Localization delegates
          localizationsDelegates: AppLocalizations.localizationsDelegates,

          // Theme
          theme: ThemeData(
            colorScheme: ColorScheme.fromSeed(
              seedColor: const Color(0xFF12633B),
            ),
            useMaterial3: true,
          ),

          // First screen
          home: _session == null
              ? LoginScreen(
                  onLogin: (session) => setState(() => _session = session),
                )
              : HomeScreen(
                  session: _session!,
                  onSignOut: () => setState(() => _session = null),
                ),
        );
      },
    );
  }
}
