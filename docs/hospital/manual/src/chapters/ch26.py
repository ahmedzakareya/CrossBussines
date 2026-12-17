ID = 'ch26'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الخامس والعشرون', 'CHAPTER TWENTY-FIVE', 'Chapter 25'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: تجهيز السرير وإسكان المريض', 'Case three: readying the bed and accommodating the patient'
AR_TOC, EN_TOC = 'الحالة الثالثة: تجهيز السرير والإسكان', 'Case three: the bed and the admission'
AR_RUN, EN_RUN = 'الفصل الخامس والعشرون · الإسكان', 'Chapter 25 · The admission'
AR_PATH = 'الطريق: <b>الخدمات المساندة ← النظافة والنقل والمغسلة</b>، ثم <b>التنويم ← الأسرة والغرف</b>'
EN_PATH = 'The way: <b>Support services › Housekeeping, porters &amp; laundry</b>, then <b>Inpatient › Beds &amp; rooms</b>'
AR = '''
  <p class="open"><span class="w">قررت</span> الطوارئ تنويم المريض في الباطنة، فلا بد له من سرير. والسرير الذي يخرج منه مريض لا يعود متاحًا حتى يُنظَّف: فعند الخروج يصير السرير «تنظيف»، ويفتح النظام طلب نظافة له في الخدمات المساندة. وكانت أسرّة الباطنة الخالية في الدور الأول كلها بانتظار التنظيف، فبدأ الإسكان من هناك.</p>
  <h3>طلب النظافة</h3>
  <p>في شاشة <b>النظافة والنقل والمغسلة</b> عدد الطلبات المفتوحة، والأسرّة التي تنتظر التنظيف، ومتوسط الاستجابة، وما أُنجز اليوم، ثم قائمة الطلبات برقم كل طلب ونوعه ومكانه وحالته. ومنها الطلب <span class="ltr">SJ-000009</span>: نظافة سرير <span class="ltr">102-A</span> في الغرفة 102 بعد خروج مريض.</p>
  <figure><img src="img/86-case3-desk.png" alt=""><figcaption><span class="fn">الشكل 63</span>شاشة النظافة والنقل والمغسلة: الأعداد في الأعلى، وطلب خدمة جديد، وقائمة الطلبات بحالاتها.</figcaption></figure>
  <p>يأخذ عامل النظافة الطلب بزر الأخذ أمامه، فيسأل النظام قبل ذلك، ثم يصير الطلب «جارٍ» باسم من أخذه والوقت منذ أخذه. فإذا فرغ ضغط <b>نُفذ</b>، فسأله النظام عن ملاحظة إن كانت له ملاحظة. وكُتب هنا: نُظّف السرير وعُقّم وغُيّرت الأغطية.</p>
  <figure><img src="img/87-case3-take.png" alt=""><figcaption><span class="fn">الشكل 64</span>أخذ طلب النظافة: يسأل النظام قبل أن يُنسب الطلب إلى من أخذه.</figcaption></figure>
  <figure><img src="img/88-case3-done.png" alt=""><figcaption><span class="fn">الشكل 65</span>إتمام الطلب مع ملاحظة اختيارية.</figcaption></figure>
  <p>وبإتمام طلب النظافة يعود السرير «متاحًا» من تلقاء نفسه. ولا يُغيِّر إتمامُ الطلب سريرًا عليه مريض، فلا يعود متاحًا إلا سرير كان بانتظار التنظيف.</p>
  <h3>اختيار السرير</h3>
  <p>في شاشة <b>الأسرة والغرف</b> مخطط كل دور بغرفه وأسرّته، ولون كل سرير بحالته: متاح، أو مشغول، أو تنظيف، أو محجوز، أو مغلق. ويُضغط السرير فتظهر غرفته ونوعها وسعرها اليومي. والسرير <span class="ltr">102-A</span> في غرفة مزدوجة بسعر 45.000 دينار في اليوم، وفي أسفله زر <b>إسكان مريض هنا</b>. أما السرير غير المتاح فلا يظهر فيه هذا الزر، ويكتب النظام أنه غير متاح للإسكان.</p>
  <figure><img src="img/89-case3-bed.png" alt=""><figcaption><span class="fn">الشكل 66</span>السرير 102-A بعد تنظيفه: متاح، وفيه زر الإسكان.</figcaption></figure>
  <h3>الإسكان</h3>
  <p>في نافذة <b>إسكان مريض</b> يُبحث عن المريض بالاسم أو رقم الملف أو الهوية. فإذا اختير ظهرت بطاقته بعمره ونوعه وحساسيته، وظهرت <b>الغرف المناسبة التي بها سرير متاح</b> بأسعارها. ويستبعد النظام من تلقاء نفسه الغرف المشتركة التي فيها مريض من الجنس الآخر، والأجنحة المخصصة للجنس الآخر. وظهرت هنا الغرفة 102 في <b>جناح 1 — باطنة رجال</b>، وغرفتا العناية المركزة. وتحت المخطط السرير المختار، وسعره اليومي، وجناحه، وحقل <b>التشخيص</b>. والتشخيص هنا مبدئي واختياري، وتُرك فارغًا، لأن الطبيب يسجّل التشخيص في الجناح. ثم ضُغط <b>تأكيد الإسكان</b>، فحُفظ الإسكان.</p>
  <figure><img src="img/90-case3-admit.png" alt=""><figcaption><span class="fn">الشكل 67</span>نافذة الإسكان: المريض وحساسيته، والغرف المناسبة، والسرير على مخطط الغرفة، وسعره وجناحه.</figcaption></figure>
  <p>وبالإسكان صار السرير «مشغولًا» بصورة المريض واسمه، وفتح النظام فاتورة الإقامة <span class="ltr">BILL-000100</span>. وإلى هذه الفاتورة يُحمَّل ما يُطلب للمريض في أثناء إقامته، وتُحسب عليها أيام الإقامة بسعر السرير.</p>
  <figure><img src="img/91-case3-plan.png" alt=""><figcaption><span class="fn">الشكل 68</span>مخطط الدور الأول بعد الإسكان: المريض في السرير 102-A من جناح باطنة الرجال.</figcaption></figure>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>طلب النظافة</dt><dd><span class="ltr">SJ-000009</span> · سرير <span class="ltr">102-A</span> · نُفذ</dd>
    <dt>السرير</dt><dd><span class="ltr">102-A</span> · غرفة 102 مزدوجة · 45.000 د.ك في اليوم</dd>
    <dt>الجناح</dt><dd>جناح 1 — باطنة رجال</dd>
    <dt>الإقامة</dt><dd>المريض <span class="ltr">MRN-100030</span> · فاتورة الإقامة <span class="ltr">BILL-000100</span></dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">The</span> emergency department decided to admit the patient to internal medicine, so they need a bed. A bed a patient leaves is not available again until it is cleaned: at discharge the bed becomes "Cleaning" and the system opens a cleaning job for it in support services. All the free internal-medicine beds on the first floor were waiting to be cleaned, so the admission began there.</p>
  <h3>The cleaning job</h3>
  <p>The <b>Housekeeping, porters &amp; laundry</b> screen shows the jobs open, the beds waiting to be cleaned, the average response and the jobs done today, then the list of jobs with each job's number, kind, place and state. Among them is <span class="ltr">SJ-000009</span>: cleaning bed <span class="ltr">102-A</span> in room 102 after a patient left.</p>
  <figure><img src="img/en/86-case3-desk.png" alt=""><figcaption><span class="fn">Figure 63.</span>The housekeeping, porters and laundry screen: the counts at the top, a new job request, and the list of jobs with their states.</figcaption></figure>
  <p>A housekeeper takes the job with <b>I'll take it</b>; the system asks first, and the job then shows as "Taken" with who took it and how long ago. When the work is finished, <b>Done</b> is pressed and the system asks for a note, if there is one. The note here: bed cleaned, disinfected and linen changed.</p>
  <figure><img src="img/en/87-case3-take.png" alt=""><figcaption><span class="fn">Figure 64.</span>Taking the cleaning job: the system asks before the job is put in the taker's name. (The Arabic screen.)</figcaption></figure>
  <figure><img src="img/en/88-case3-done.png" alt=""><figcaption><span class="fn">Figure 65.</span>Finishing the job, with an optional note. (The Arabic screen.)</figcaption></figure>
  <p>Finishing a cleaning job makes the bed "Available" again on its own. It never changes a bed with a patient in it: only a bed that was waiting to be cleaned becomes available.</p>
  <h3>Choosing the bed</h3>
  <p>The <b>Beds &amp; rooms</b> screen shows a plan of each floor with its rooms and beds, each bed coloured by its state: available, occupied, cleaning, reserved or closed. Pressing a bed shows its room, the room type and its daily rate. Bed <span class="ltr">102-A</span> is in a double room at 45.000 dinars a day, with an <b>Accommodate a patient here</b> button at its foot. A bed that is not available has no such button, and the system says it is not available to accommodate.</p>
  <figure><img src="img/en/89-case3-bed.png" alt=""><figcaption><span class="fn">Figure 66.</span>Bed 102-A once cleaned: available, with the accommodate button. (The Arabic screen.)</figcaption></figure>
  <h3>The admission</h3>
  <p>In the <b>Accommodate a patient</b> window the patient is searched by name, file number or ID. Once chosen, their card shows their age, sex and allergy, together with the <b>Suitable rooms with a free bed</b> and their rates. The system leaves out on its own any shared room with a patient of the other sex, and any ward kept for the other sex. Here it offered room 102 in <b>Ward 1 - Medical (male)</b>, and the two intensive-care rooms. Under the plan are the chosen bed, its daily rate, its ward and a <b>Diagnosis</b> field. The diagnosis here is a provisional one and optional; it was left empty, as the doctor records the diagnosis on the ward. <b>Confirm accommodation</b> was then pressed, and the admission was saved.</p>
  <figure><img src="img/en/90-case3-admit.png" alt=""><figcaption><span class="fn">Figure 67.</span>The accommodate window: the patient and their allergy, the suitable rooms, the bed on the room plan, its rate and ward. (The Arabic screen.)</figcaption></figure>
  <p>With the admission, the bed became "Occupied", showing the patient's photo and name, and the system opened the stay's bill, <span class="ltr">BILL-000100</span>. Whatever is ordered for the patient during the stay is charged to this bill, and so are the days of the stay at the bed's rate.</p>
  <figure><img src="img/en/91-case3-plan.png" alt=""><figcaption><span class="fn">Figure 68.</span>The first-floor plan after the admission: the patient in bed 102-A of the men's internal medicine ward.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Cleaning job</dt><dd><span class="ltr">SJ-000009</span> · bed <span class="ltr">102-A</span> · done</dd>
    <dt>Bed</dt><dd><span class="ltr">102-A</span> · double room 102 · 45.000 KWD a day</dd>
    <dt>Ward</dt><dd>Ward 1 - Medical (male)</dd>
    <dt>Stay</dt><dd>patient <span class="ltr">MRN-100030</span> · stay bill <span class="ltr">BILL-000100</span></dd>
  </dl></aside>
'''
