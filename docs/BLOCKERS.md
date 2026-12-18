# Зовнішні залежності перевірок

- Немає виданого сертифіката Authenticode. Підписування використовує HOSTDESK_PFX, HOSTDESK_PFX_PASSWORD і TIMESTAMP_URL. Без них збірки явно unsigned.
- Пристрій Windows Hello, фізичні датчики та інтерактивна сесія Windows недоступні. Нативну частину перевіряє Windows CI у межах доступних можливостей.
