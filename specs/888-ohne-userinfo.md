# E-Mail und Name aus Token oder Datenbank statt aus der Userinfo (#888)

## Umsetzung

Die Userinfo ist der Endpunkt des Identity Providers unter `Auth:UserInfoUrl`, der zu einem Access Token `sub`, E-Mail und Name nennt. Heute fragt geopilot sie bei jeder angemeldeten Anfrage. Neu nimmt `GeopilotUserResolver` E-Mail und Name in dieser Reihenfolge:

1. Aus dem, was die Authentifizierung schon geprüft hat: im Modus Jwt aus dem Access Token, im Modus Opaque aus der Antwort der Introspection. Weichen sie von der Datenbank ab, schreibt er sie wie heute.
2. Sonst aus der Tabelle `Users`, gefunden über `sub`, ohne zu schreiben.
3. Nur für eine Person, die dort noch fehlt, aus der Userinfo, um sie anzulegen. Ist der Identity Provider dann nicht erreichbar, gibt es wie heute 503.

Damit fragt eine angemeldete Anfrage einer bekannten Person im Modus Jwt den Identity Provider nicht mehr, bei jedem Identity Provider und auf jeder Instanz. Fällt er aus, arbeiten bekannte Personen weiter, bis ihr Token abläuft. Im Modus Opaque bleibt die Introspection bei jeder Anfrage, ein Ausfall ergibt dort weiterhin 503.

Abgleich beim Laden der Oberfläche: `GET api/v1/user/self`, das das Frontend nach der Anmeldung und beim Laden aufruft, fragt die Userinfo auch für eine bekannte Person, wenn Schritt 1 nichts liefert, und schreibt geänderte Werte. Antwortet sie nicht oder ohne vollständige Angaben, liefert der Endpunkt die Werte aus der Datenbank, ohne 503, und geopilot loggt eine Warnung. So kommen Änderungen aus dem Identity Provider auch ohne Angaben im Token an.

Die Regel im Einzelnen:

- Vollständig sind die Angaben mit `email` und einem Namen nach `Auth:UserNameClaims`. Der Name setzt sich zusammen wie heute aus der Userinfo: Claims ohne Wert fallen weg, und die Namen der Claims gelten ohne Rücksicht auf Gross- und Kleinschreibung. `GeopilotUserInfoService` und der Resolver teilen sich diese Regel.
- `OpaqueTokenHandler` übernimmt `email` und die Claims aus `Auth:UserNameClaims` aus der Introspection in den Principal, den er heute nur mit `sub` baut. So liest der Resolver in beiden Modi aus `HttpContext.User`. Nennt die Introspection weder `sub` noch `client_id`, fragt er wie heute die Userinfo, weil nur sie die Person nennt.
- `PrefetchUserInfoAsync`, das einen Ausfall schon während der Authentifizierung zu 503 macht, fragt nur noch im Fall 3. Ein registrierter Maschinen-Client wird wie heute zuerst ausgeschlossen. Der Cache pro Anfrage im Service bleibt.
- Als `shortcut:` markiert: Hat eine Person nach einer Namensänderung zwei Sessions mit Tokens von vorher und nachher, überschreiben sie sich in Schritt 1 gegenseitig, bis das ältere Token abläuft. Abhilfe wäre ein Zeitstempel am Benutzer.

Was Betrieb und Doku dazu wissen müssen:

- Ändert eine Person im Identity Provider E-Mail oder Name, übernimmt geopilot das mit dem nächsten Token, wenn es die Angaben trägt, sonst beim nächsten Laden der Oberfläche. Wer nur über die API arbeitet, gleicht ohne Angaben im Token nicht ab.
- Ein Konto, das nur im Identity Provider gesperrt wird, bleibt angemeldet, bis sein Token abläuft, bei ZITADEL standardmässig bis zu 12 Stunden. So verhält sich geopilot im Modus Jwt auf den offenen Endpunkten schon heute. Sofort wirkt das Deaktivieren in der Verwaltung von geopilot; wer im Identity Provider schneller sperren will, kürzt dort die Laufzeit der Access Tokens.
- Nötig ist nicht, dass ein Identity Provider E-Mail und Name ins Access Token legt. Tut er es, entfällt die Userinfo auch bei der ersten Anmeldung, und Änderungen kommen mit jedem neuen Token an. Keycloak tut es standardmässig, ZITADEL mit einer Action `preaccesstoken`.

Doku: Das README sagt im Abschnitt zur Authentifizierung, woher geopilot E-Mail und Name nimmt, wann es die Userinfo noch fragt, und nennt die Folgen. `Auth:UserInfoUrl` bleibt nötig.

CHANGELOG unter Changed: geopilot no longer asks the identity provider's user info on every signed-in request. It takes a person's email and name from the access token or the introspection response, otherwise from its own user table, and asks the user info only to create a person and when the web interface loads (`GET api/v1/user/self`). With JSON Web Tokens, known persons keep working through an outage of the identity provider. A changed email or name arrives with the next token or page load; an account disabled only in the identity provider stays signed in until its token expires.

## Code-Review

Sicherheitsrelevant, weil es die Authentifizierung betrifft:

- `GeopilotUserResolver`: die Reihenfolge Token, Datenbank, Userinfo, wann die Angaben als vollständig gelten, und dass ein registrierter Maschinen-Client weiterhin nie als Person gilt.
- `OpaqueTokenHandler`: welche Felder der Introspection in den Principal kommen.
- `AuthenticationExtensions` (`OnTokenValidated`): dass ein nicht erreichbarer Identity Provider nur noch für eine unbekannte Person ohne Angaben im Token 503 ergibt.
- `UserController.GetSelfAsync`: der Abgleich, und dass er bei einem Ausfall die Werte aus der Datenbank liefert.

## Prüfung

- `GeopilotUserResolverTest`:
  - Ein Token mit `email` und `name` legt die Person ohne Userinfo an und schreibt einen geänderten Namen.
  - Mit `Auth:UserNameClaims` `givenname` und `surname` setzt sich der Name aus beiden Claims zusammen, mit nur `givenname` aus diesem.
  - Ohne Angaben im Token nimmt der Resolver für eine bekannte Person die Datenbank, ohne Userinfo und ohne zu schreiben. Eine unbekannte legt er mit der Userinfo an.
  - `PrefetchUserInfoAsync` fragt nur für eine unbekannte Person ohne Angaben im Token.
  - Der Abgleich schreibt einen geänderten Namen aus der Userinfo. Mit einem nicht erreichbaren Identity Provider oder einer Antwort ohne Angaben bleiben die Werte aus der Datenbank.
  - Ein registrierter Maschinen-Client mit `email` und `name` im Token gilt nicht als Person.
- `JwtSecurityTest`, mit nicht erreichbarem Identity Provider und einem Token ohne E-Mail und Name: Für eine bekannte Person antworten ein Admin-Endpunkt und `GET api/v1/user/self` mit 200, für eine unbekannte mit 503. Der Fall mit dem Admin-Endpunkt hält fest, dass der Autorisierungspfad ohne Aufruf des Identity Providers auskommt.
- `OpaqueTokenHandlerTest`: Nennt die Introspection `email` und `name`, trägt der Principal beide, sonst nur `sub`.
- Smoke-Test, lokal mit Keycloak:
  - Anmelden, in der Verwaltung blättern, dann Keycloak stoppen. Ohne die Seite neu zu laden, arbeitet die Verwaltung weiter, bis das Token abläuft (im Entwicklungs-Realm nach fünf Minuten).
  - Im Realm bei den Mappern für E-Mail und Name «Add to access token» ausschalten und neu anmelden: geopilot arbeitet weiter. Den Namen in Keycloak ändern und die Oberfläche neu laden: geopilot zeigt den neuen Namen.
