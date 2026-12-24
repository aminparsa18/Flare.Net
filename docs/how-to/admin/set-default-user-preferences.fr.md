# Définir les préférences par défaut des nouveaux utilisateurs

Choisissez le thème, la disposition et le fuseau horaire que chacun voit en ouvrant le tableau de bord pour la première fois, par exemple le mode sombre et UTC pour tout le monde. Chaque utilisateur peut ensuite les modifier pour lui-même.

## Définir les valeurs par défaut

1. Connectez-vous en tant qu'Admin global et ouvrez **Settings > User defaults**.
2. Choisissez une valeur pour chaque préférence à définir : thème, navigation, densité des tableaux, largeur du contenu, fuseau horaire d'affichage. Laissez les autres sur **Built-in**.
3. Sélectionnez **Save**.

Un utilisateur reçoit le changement au prochain chargement d'une page. Chaque changement est écrit dans le journal d'audit (`ui-defaults`).

## Qui reçoit les valeurs par défaut

- **Les utilisateurs qui n'ont jamais modifié leurs préférences** suivent les valeurs par défaut, y compris leurs changements ultérieurs.
- **Les utilisateurs qui ont modifié une préférence** gardent leurs réglages. L'apparence (thème, navigation, densité, largeur du contenu) et les réglages régionaux (fuseau horaire) comptent séparément : une personne qui a choisi son propre thème reçoit quand même votre fuseau horaire par défaut.
- **Les utilisateurs antérieurs à l'arrivée de ce réglage dans Flare** gardent leur fuseau horaire, car les anciennes versions l'enregistraient dès la première visite. Ils peuvent le changer sous **Settings > Regional**.

Pour revenir à l'apparence par défaut, un utilisateur sélectionne **Reset to defaults** sous **Settings > Appearance & layout**.

## Supprimer les valeurs par défaut

Sélectionnez **Clear all**. Les utilisateurs qui suivaient ces valeurs reviennent à celles de Flare : thème du système, navigation en haut, densité confortable, pleine largeur et fuseau horaire du navigateur.
