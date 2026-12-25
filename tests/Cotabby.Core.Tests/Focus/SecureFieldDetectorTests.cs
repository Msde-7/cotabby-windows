using Cotabby.Core.Focus;

namespace Cotabby.Core.Tests.Focus;

public sealed class SecureFieldDetectorTests
{
    [Fact]
    public void IsSecure_PlainTextField_IsFalse() =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, "text field", "Email", null));

    [Fact]
    public void IsSecure_UnrelatedSearchField_IsFalse() =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, "text field", "Search", "Type to search"));

    [Fact]
    public void IsSecure_NullAndEmptyMarkers_AreIgnored() =>
        Assert.False(SecureFieldDetector.IsSecure("", null, "", null, ""));

    [Theory]
    [InlineData("secure text field")]
    [InlineData("AXSecureTextField")]
    [InlineData("Password")]
    [InlineData("PASSWORD")]
    public void IsSecure_MatchesAMarkerInsideAnyTextIgnoringCase(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("secure")]
    [InlineData("password")]
    [InlineData("passcode")]
    [InlineData("passphrase")]
    [InlineData("cvv")]
    [InlineData("cvc")]
    [InlineData("security code")]
    [InlineData("verification code")]
    [InlineData("one-time code")]
    [InlineData("one time code")]
    [InlineData("social security")]
    [InlineData("card number")]
    [InlineData("credit card")]
    public void IsSecure_EverySensitiveMarkerTripsInAnyPosition(string sensitive)
    {
        for (int position = 0; position < 3; position++)
        {
            var markers = new string?[3];
            markers[position] = $"Enter {sensitive} here";

            Assert.True(SecureFieldDetector.IsSecure(markers), $"{sensitive} at {position}");
        }
    }

    [Theory]
    [InlineData("Passwort")]
    [InlineData("Kennwort eingeben")]
    [InlineData("MOT DE PASSE")]
    [InlineData("Contraseña")]
    [InlineData("CONTRASEÑA")]
    [InlineData("Digite sua senha")]
    [InlineData("Wachtwoord")]
    [InlineData("Lösenord")]
    [InlineData("Salasana")]
    [InlineData("Hasło")]
    [InlineData("Введите пароль")]
    [InlineData("ПАРОЛЬ")]
    [InlineData("パスワードを入力")]
    [InlineData("请输入密码")]
    [InlineData("輸入密碼")]
    [InlineData("비밀번호")]
    [InlineData("Numéro de carte")]
    [InlineData("Código de seguridad")]
    public void IsSecure_MatchesLocalizedMarkersIgnoringCase(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("Your API keys")]
    [InlineData("AWS secret access key")]
    [InlineData("Personal access token")]
    [InlineData("Private key")]
    [InlineData("Secret Recovery Phrase")]
    [InlineData("Seed phrase")]
    [InlineData("SSN (last 4 digits)")]
    public void IsSecure_SecretsThatAreNotPasswords(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("Token count")]
    [InlineData("Keyboard shortcut")]
    [InlineData("Primary key column")]
    [InlineData("CSS classnames")]
    [InlineData("Lessons learned")]
    public void IsSecure_WordsNearASecretAreNotSecure(string marker) =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("Suche")]
    [InlineData("Rechercher")]
    [InlineData("Nachricht schreiben")]
    [InlineData("Escribe un comentario")]
    [InlineData("メッセージを入力")]
    [InlineData("搜索")]
    [InlineData("Сообщение")]
    [InlineData("Postal PIN code")]
    // A marker inside another word: a review, to draw, cryptocurrency, encryption, cryptography.
    [InlineData("Escreva sua resenha")]
    [InlineData("Desenhar um diagrama")]
    [InlineData("암호화폐 뉴스")]
    [InlineData("파일 암호화 설정")]
    [InlineData("密码学笔记")]
    [InlineData("密碼學筆記")]
    public void IsSecure_LocalizedEverydayFieldsAreNotSecure(string marker) =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("Senha")]
    [InlineData("Confirme as senhas")]
    [InlineData("Nova senha:")]
    [InlineData("(senha)")]
    [InlineData("암호")]
    [InlineData("암호를 입력하세요")]
    [InlineData("새 암호 확인")]
    [InlineData("密码")]
    [InlineData("确认密码")]
    [InlineData("Passwortbestätigung")]
    [InlineData("Anmeldepasswort")]
    [InlineData("Engångslösenord")]
    [InlineData("Podaj hasło")]
    [InlineData("Zadejte heslo")]
    [InlineData("Şifrenizi girin")]
    [InlineData("sifre")]
    [InlineData("Parola")]
    [InlineData("losenord")]
    [InlineData("Potwierdź hasła")]
    [InlineData("Подтверждение пароля")]
    public void IsSecure_LocalizedMarkersAtAWordOrCompoundStillMatch(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));
}
