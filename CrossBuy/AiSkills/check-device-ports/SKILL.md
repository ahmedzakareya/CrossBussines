---
name: check-device-ports
description: How to see whether a medical device (a lab analyser, a glucose meter hub, an ECG cart) can reach the hospital - whether the port it connects to is open, why not if it is not, and when the last message came. Use when someone asks whether the analyser is connected, why results stopped coming from a device, or whether a port is listening.
license: Proprietary
allowed-tools:
metadata:
  module: Hospital
  action: consult
  title-ar: التحقق من اتصال الأجهزة الطبية
  title-en: Check that the medical devices are connected
  keywords: هل جهاز التحاليل متصل, اتصال الأجهزة, منفذ الجهاز, الجهاز لا يرسل, لا رسائل من الجهاز, المنفذ مستخدم, is the analyser connected, device port, listening port, device not sending
  screen: Hospital/Interfaces
---

# Check that the medical devices are connected

Each device that connects to the hospital does so on a port of the server. The interfaces screen shows, under each
interface's name, whether that port is open, the last message and what the device was told. The key is never shown.

## العربية

1. افتح «واجهات الأجهزة» من إعدادات المستشفى (تحتاج صلاحية الإدارة).
2. تحت اسم كل واجهة يظهر سطر «منفذ الاستماع» بالعنوان والمنفذ، ثم «يستمع منذ …» أو بالأحمر «لا يستمع» مع السبب، مثل «المنفذ مستخدم» أو «العنوان غير موجود على هذا الخادم».
3. تحته «آخر رسالة» بوقتها وما رُدّ به على الجهاز (AA قُبلت كلها). فإن مرّت على المنفذ مدة بلا رسائل تظهر بالأحمر «لا رسائل منذ …». المدة هي ساعات «تنبيه الصمت» للواجهة إن ضُبطت، وإلا 24 ساعة.
4. يمكن السؤال من زر «المساعد» في أي شاشة من شاشات المستشفى: «هل جهاز التحاليل متصل؟».

## English

1. Open «Machine interfaces» from the hospital settings (needs the manage permission).
2. Under each interface's name, the «Listening port» line gives the address and port, then «listening since …», or in red «not listening» with the reason, such as «the port is in use» or «the address is not on this server».
3. Below it, «Last message» with its time and what the device was told (AA: all accepted). When the port has been quiet for its span, it says in red «No message since …». The span is the interface's «Silence alarm» hours where set, else 24 hours.
4. You can also ask from the «Assistant» button on any hospital screen: «Is the analyser connected?».
