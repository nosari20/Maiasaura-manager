# MAIASAURA Manager

[![Build](../../actions/workflows/build.yml/badge.svg)](../../actions/workflows/build.yml)

[English](README.md)

Une application Windows pour gérer la carte mémoire du lecteur audio pour enfants MAIASAURA (MAÏA) : titres, playlists, ordre de lecture, et intros vocales qui annoncent le contenu de chaque dossier, puisque le lecteur n'a pas d'écran.

> Projet non officiel, sans lien avec MAIASAURA ni approbation de sa part. Le nom sert seulement à indiquer avec quel lecteur l'application fonctionne.

![Fenêtre principale](docs/main.fr.png)

## Ce qu'elle fait

- **Titres :** ajoutez-les avec un bouton ou en déposant des fichiers, puis renommez, réordonnez, écoutez, masquez ou retirez-les. Les MP3 sont copiés tels quels ; les fichiers M4A, AAC, WAV, FLAC et WMA sont convertis en MP3.
- **Playlists :** une playlist est un dossier. Créez-en un et copiez-y des titres.
- **Intros vocales :** une première piste qui annonce le contenu du dossier, avec une voix de Windows, votre propre enregistrement ou un fichier audio.
- **Essayer comme sur le lecteur :** les quatre boutons du lecteur à l'écran, pour vérifier le résultat avant d'enregistrer.
- **Français et anglais :** selon la langue de Windows, ou au choix avec le bouton de langue.

![Lecteur simulé](docs/player.fr.png)

## Installation

1. Téléchargez `MAIASAURA-Manager.exe` depuis la [dernière version](../../releases/latest).
2. Lancez-le. Il n'y a rien à installer.

Il faut Windows 10 (2004) 64 bits ou plus récent. L'exe n'est pas signé : Windows peut afficher « Windows a protégé votre ordinateur ». Le fichier `SHA256SUMS.txt` permet de vérifier le téléchargement.

## Utilisation

1. Mettez la carte dans son adaptateur USB et branchez-le sur le PC.
2. Faites vos modifications.
3. Cliquez sur **Enregistrer sur la carte**, puis sur **Éjecter**.

Pour des intros en français, Windows a besoin d'une voix française : Paramètres > Heure et langue > Voix > Gérer les voix.

## Ce qu'elle fait de votre carte

- Le lecteur suit l'ordre de création des éléments sur la carte, pas les noms de fichiers. L'enregistrement retire les éléments et les remet dans l'ordre, sans réécrire les titres, puis relit la carte pour vérifier.
- Le premier enregistrement copie toute la carte dans `Documents\MAIASAURA backups`. Ce que vous retirez ensuite y est aussi copié.
- Si la carte est débranchée pendant un enregistrement, l'application termine le travail dès qu'elle la retrouve.
- Une intro vocale est un fichier nommé `000 - Voice intro.mp3`. Un titre masqué porte l'extension `.mp0`, que le lecteur ignore.
- Rien n'est envoyé sur le réseau.

La carte doit être en FAT32, comme à l'achat.

## Compiler

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download) sous Windows.

```
dotnet test tests
dotnet publish src/App -c Release -o dist
```

Pour participer, y compris avec une traduction, voir [CONTRIBUTING.md](CONTRIBUTING.md) (en anglais).

## Licence

[MIT](LICENSE). L'exe publié contient aussi .NET et le Windows App SDK, sous [leurs propres licences](THIRD-PARTY-NOTICES.md).
